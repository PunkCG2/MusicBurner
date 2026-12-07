# MusicBurner — Documento de diseño

Fecha: 2026-12-04 · Estado: borrador para aprobación (revisado tras la revisión independiente de Fable)

## 1. Intención

MusicBurner es una aplicación de escritorio para **quemar CDs de audio (Red Book / CD-DA)**, no CDs de datos. Es ante todo para uso personal del autor, con la posibilidad de publicarla como código abierto. El objetivo central es que el disco resultante suene correctamente en cualquier reproductor de CD y que **la información del disco (CD-Text) se muestre en los reproductores capaces de leerla** (estéreos de auto, equipos hi-fi, etc.).

Uso típico: mayormente álbumes completos, ocasionalmente compilaciones de varias fuentes.

## 2. Objetivos, no-objetivos y anti-objetivos

**Objetivos (v1)**
- Quemar CDs de audio en modo Disc-At-Once (SAO) con CD-Text, a partir de archivos MP3, FLAC, WAV y WMA.
- Copiar automáticamente los tags de los archivos (ID3, Vorbis comments, ASF) a CD-Text, y permitir editarlos antes de quemar.
- Aplicar datos a varias pistas sin editarlas una por una: herencia desde el álbum y relleno por selección múltiple.
- Detectar la unidad, sus capacidades (CD-Text, velocidades) y el disco insertado: tipo, estado y capacidad real, incluidos Mini CD.
- Distribuirse como **un único `.exe` portable**, sin instalación.
- Guardar y abrir compilaciones como **archivo de proyecto**, y escribir los cambios de tags en los archivos originales cuando el usuario lo pida.
- Interfaz en **español e inglés**.
- **Reproductor de CD** (añadido después de v1): modo Play para escuchar discos quemados y cualquier CD de audio. Diseño en `2026-12-06-cd-player-design.md`.
- **Ripeo de CD** (añadido después de v1): modo Rip que archiva un CD de audio en FLAC o MP3 con desfase corregido y doble lectura, nombres de MusicBrainz o del CD-Text. Diseño en `2026-12-06-cd-rip-design.md`.
- **Verificar el disco al terminar de quemar**: releer el audio, la TOC y el CD-Text, y compararlos con lo que se envió (§9.5).
- **v1 es solo para Windows.** El port a Linux llega después de terminar Windows, con la misma UI. En v1 solo se cuida que nada obligue a refactorizar para ese port (§5.1, §9.6).

**No-objetivos (v1)**
- CDs de datos, MP3-CD, DVD, Blu-ray.
- Discos multisesión o CD-Extra.
- Archivos con DRM (WMA protegido): se rechazan con un aviso.
- Instalador, integración con el menú contextual del Explorador, asociaciones de archivo, auto-actualización.
- Registro de Disc IDs en MusicBrainz. Se descartó porque MusicBrainz pide no registrar CDs quemados en casa: su TOC difiere de la del disco prensado.
- Implementar o probar el backend de Linux (transporte `SG_IO`, detección por sysfs/udev, empaquetado). Se diseña aquí y se construye después de v1.

**Anti-objetivos** (cosas que harían fracasar la app aunque "funcione")
- Discos que no se reproducen en equipos estándar, o que cortan el inicio de la primera pista.
- Gastar discos sin avisar claramente antes: excedente de tiempo, CD-Text excedido, caracteres inválidos, unidad sin CD-Text.
- Depender de ejecutables externos en Windows, o exigir instalación.
- Una UI que se vea distinta entre Windows y Linux.

## 3. Restricciones

- **Ejecutable único**: `dotnet publish` self-contained con `PublishSingleFile` e `IncludeNativeLibrariesForSelfExtract`. Si algo no cabe en un solo archivo, la alternativa aceptada es una carpeta portable que solo se descomprime, y hay que avisar antes de tomar ese camino.
- **Sin permisos de administrador.**
  - En Windows, todos los comandos a la unidad pasan por IMAPI2 (`IDiscRecorder2Ex`), que no los requiere. Que la escritura también funcione así lo confirma el spike.
  - En Linux (port), basta con que el usuario pertenezca al grupo `cdrom`/`optical`.
- **Configuración portable**: `MusicBurner.settings.json` junto al ejecutable. Si esa carpeta no se puede escribir, se usa `Environment.SpecialFolder.ApplicationData` (`%APPDATA%` en Windows, `~/.config` en Linux) y se avisa en Opciones.
- **Plataformas**: Windows 10/11 x64 en v1. Linux x64 después, **sin refactorizar**. El código compartido compila y pasa sus pruebas en Linux desde el primer día (§5.1).
- **Hardware de referencia del autor**: HL-DT-ST DVD+-RW GU90N, firmware A1C1, **conectada por USB** (USBSTOR). Valores medidos con IMAPI2:
  - Feature 002Eh = `0x6F`: BUF, SAO, Raw, Test Write, CD-RW y R-W.
  - Velocidades reportadas: 1800, 1199 y 750 sectores/s, es decir 24x, 16x y 10x (redondeando).
  - Un CD-R de 80 min reporta `TotalSectorsOnMedia` = 359 843 (79:57). Es una cifra de IMAPI para datos; la capacidad DAO real se lee del ATIP (§9.1).
- **Una sola unidad física**: las pruebas con hardware requieren al usuario presente para cambiar discos y cerrar la bandeja, y solo un proceso o agente puede usar la unidad a la vez.

## 4. Enfoques considerados

| Enfoque | Resumen | Resultado |
|---|---|---|
| **A. C# / .NET + Avalonia, motor SAO propio sobre transporte de plataforma** | UI dibujada con Skia, idéntica en Windows y Linux. FFmpeg incrustado para decodificar y TagLib# para tags. Motor MMC SAO propio para quemar, leer capacidades y verificar. Lo entrega IMAPI2 (`IDiscRecorder2Ex`) en Windows y `SG_IO` en Linux (port). | **Elegido** |
| A-IMAPI. Igual que A, pero quemando con IMAPI2 de alto nivel (`IRawCDImageCreator` / `MsftDiscFormat2RawCD`) | Usa la ruta nativa de Windows, pero exige un motor distinto para Linux y no ofrece simulación. | Respaldo en Windows (§9.4) |
| B. Con `cdrdao`/`cdrecord` empaquetado | Llega rápido a un primer CD, pero necesita `.exe` externos y `cygwin1.dll`. | Plan B (§11.1) |
| A′. Rust + Slint/egui | Ejecutable de 10–15 MB, pero UI menos madura y sin lector de tags WMA. | Descartado |
| C. Python + Qt | Ejecutable pesado, y el mismo problema de backend que B. | Descartado |

**Por qué A (decisión del usuario, tras la revisión):**
- Un solo motor de quemado, el mismo en Windows y en Linux. El port solo añade un transporte (`SG_IO`) y un detector de unidades.
- La simulación (Test Write) funciona de forma nativa.
- IMAPI2 se sigue usando en Windows, pero como transporte de comandos y para detectar unidades.

**Qué se construye en v1 y qué queda para el port**

| Pieza | v1 (Windows) | Port a Linux |
|---|---|---|
| UI, Core, Audio, Tags | ✓ | Compilar FFmpeg para linux-x64 |
| Layout, CD-Text, cue sheet, motor MMC SAO, consultas, borrado, verificación | ✓ (compartido) | Reutilizado tal cual |
| `IMmcTransport` | IMAPI2 `IDiscRecorder2Ex` | `SG_IO` (nuevo, unas 200 líneas) |
| `IDriveWatcher` | IMAPI2 `MsftDiscMaster2` | sysfs/udev (nuevo, delgado) |
| Respaldo `IRawCDImageCreator` | Solo si el spike SAO falla | — |

## 5. Stack técnico

| Pieza | Windows (v1) | Linux (port) | ¿Compartida? |
|---|---|---|---|
| .NET 10 LTS | ✓ | ✓ | Sí |
| Avalonia + CommunityToolkit.Mvvm | ✓ | ✓ (X11; Wayland vía XWayland) | Sí, misma UI |
| TagLib# | ✓ | ✓ | Sí, 100 % managed |
| FFmpeg (decodificar, remuestrear; codificar FLAC y MP3 con LAME para el ripeo) | DLL incrustada | `.so` incrustada | Sí: mismo código, otra compilación nativa |
| Salida de audio del reproductor de CD: miniaudio con el shim `mbaudio` | DLL incrustada | `.so` incrustada | Sí: mismo código (`MiniaudioOutput`), otra compilación nativa |
| Layout Red Book, CD-Text, cue sheet | ✓ | ✓ | Sí |
| Motor MMC: SAO, consultas, BLANK, verificación | ✓ | ✓ | Sí |
| Transporte MMC | IMAPI2 `IDiscRecorder2Ex.SendCommand*` | `ioctl(SG_IO)` sobre `/dev/sr*` | No (delgado) |
| Unidades y eventos | IMAPI2 `MsftDiscMaster2` + sondeo | sysfs + udev o sondeo | No (delgado) |
| Fuentes | Incrustadas | Incrustadas | Sí |

- **.NET 10 LTS**, con soporte hasta noviembre de 2028.
  - En la conversación se mencionó .NET 8, pero salió de soporte en noviembre de 2026.
  - Pasar después a la siguiente LTS es una actualización, no una refactorización.
  - Publicación: self-contained single-file `win-x64`.
  - **Sin Native AOT**: no es compatible con la extracción de nativos incrustados ni con el interop COM clásico.
- **Avalonia UI**, en la última versión estable al planificar y **fijada** a esa versión. MVVM con `CommunityToolkit.Mvvm`.
  - Diálogos de archivos y arrastrar y soltar solo con APIs de Avalonia (`StorageProvider`, `DragDrop`).
- **TagLib#** (`TagLibSharp`): lee y escribe ID3v1/v2, FLAC/Vorbis y ASF/WMA. Solo escribe cuando el usuario lo pide de forma explícita.
- **FFmpeg** con bindings `FFmpeg.AutoGen`, versión fijada. Licencia MIT (verificada).
  - Compilación **mínima LGPL** de `avcodec`, `avformat`, `avutil` y `swresample`. Solo incluye:
    - decodificadores: mp3, flac, pcm_* y wmav1/wmav2/wmapro/wmalossless;
    - demuxers: mp3, flac, wav y asf.
    - Sin `libavfilter`.
  - **Carga desde el single-file**: las DLL extraídas no quedan junto al `.exe`, sino en la carpeta de extracción. El builder elige una de estas soluciones:
    - (a) enlazar FFmpeg como **una sola biblioteca compartida** y resolverla con `NativeLibrary.SetDllImportResolver`;
    - (b) apuntar `ffmpeg.RootPath` a la carpeta de extracción (`AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES")`).
    - En ambos casos, **se prueba en una máquina Windows limpia**.
  - Script de compilación reproducible en `native/ffmpeg/`: win-x64 en v1, escrito para poder añadir linux-x64.
  - Reemplaza a Media Foundation, lo que también elimina el problema de las ediciones Windows N.
- **IMAPI2** (solo Windows, interop COM):
  - `MsftDiscMaster2` / `MsftDiscRecorder2`: enumerar unidades y escuchar sus eventos.
  - `IDiscRecorder2Ex`: transporte MMC (`SendCommandNoData`, `SendCommandSendDataToDevice`, `SendCommandGetDataFromDevice`), con `AcquireExclusiveAccess` / `ReleaseExclusiveAccess` durante el quemado.
  - El interop requiere declarar las interfaces a mano. El acceso a `GetFeaturePage` ya se probó desde PowerShell.
  - **Hilos**:
    - Las operaciones de unidad (quemar, borrar, verificar) corren en un **hilo de trabajo dedicado**, MTA, con sus propios objetos IMAPI2 recreados a partir del `UniqueId` de la grabadora.
    - El progreso llega a la UI con `IProgress<T>`, a través del dispatcher de Avalonia.
    - La cancelación usa un `CancellationToken`, que se revisa entre comandos WRITE.
- **Fuentes incrustadas** (licencia OFL): Inter para la UI, DSEG7 Classic para los dígitos del LCD y una monoespaciada (Share Tech Mono o JetBrains Mono) para el texto del LCD.

### 5.1 Interfaces de plataforma

```csharp
interface IMmcTransport : IDisposable {
    int MaxTransferBytes { get; }            // ≤ 64 KB por la unidad USB de referencia
    void AcquireExclusive(string appName);   // Windows: AcquireExclusiveAccess; Linux: O_EXCL
    void ReleaseExclusive();
    MmcResult Execute(ReadOnlySpan<byte> cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut,
                      TimeSpan timeout);     // devuelve estado + sense (SK/ASC/ASCQ)
}
interface IDriveWatcher { IReadOnlyList<DriveId> Drives { get; } event … DrivesChanged; IMmcTransport Open(DriveId id); }
interface IDiscBurner { void Burn(DiscLayout layout, IPcmImage image, CdTextBlock? cdText,
                                  BurnOptions options, IProgress<BurnProgress> p, CancellationToken ct); }
```

- El motor compartido implementa `IDiscBurner`, `IMediaInfoProvider` (medio, capacidad, velocidades, CD-Text), `IDiscEraser` y `IDiscVerifier` usando solo `IMmcTransport`.
- La entrada de `IDiscBurner` es **`DiscLayout` + imagen PCM + bloque CD-Text**, nunca un flujo con forma de IMAPI. Así el respaldo `IRawCDImageCreator` se implementa detrás de la misma interfaz.
- Los LBA son con signo: el lead-in usa LBA negativos.
- `App` elige la implementación de plataforma al arrancar (`OperatingSystem.IsWindows()`), con inyección de dependencias.

### 5.2 Estructura de la solución

```
MusicBurner.sln
├─ src/MusicBurner.App             Avalonia: vistas, ViewModels, temas, recursos, i18n
├─ src/MusicBurner.Core            Modelo (Proyecto, Pista, Metadatos), reglas Red Book,
│                                  DiscLayout, codificador CD-Text, archivo .mbproj
├─ src/MusicBurner.Audio           Pipeline PCM con FFmpeg, ReplayGain (R128 propio), dither
├─ src/MusicBurner.Tags            Lectura/escritura con TagLib#
├─ src/MusicBurner.Optical         Interfaces de §5.1 + motor MMC: comandos, consultas,
│                                  cue sheet, escritura SAO con CD-Text, BLANK, verificación
├─ src/MusicBurner.Platform.Windows  IMmcTransport (IDiscRecorder2Ex), IDriveWatcher
│                                    (MsftDiscMaster2); respaldo IRawCDImageCreator si hace falta
│   (port: src/MusicBurner.Platform.Linux — SG_IO + sysfs/udev; no existe en v1)
├─ native/ffmpeg/                  Script de compilación mínima de FFmpeg
└─ tests/MusicBurner.*.Tests       Unitarias: CD-Text, layout, cue sheet, motor MMC y
                                   verificación con transporte simulado, tags, audio
```

### 5.3 Reglas para que el port a Linux no requiera refactorizar

1. **Solo `Platform.*` usa APIs de un sistema operativo.** El analizador `CA1416` está activado como **error** en todos los proyectos, y el código de Windows lleva `[SupportedOSPlatform("windows")]`.
2. **Los proyectos compartidos se compilan y prueban también en Linux** desde el primer commit, en un job `ubuntu-latest` o con `dotnet test` en WSL. Es barato y detecta cualquier dependencia de Windows que se cuele. No implica construir el backend de Linux.
3. **Sin supuestos de Windows en el código compartido**:
   - `Path.Combine`;
   - no asumir que los nombres de archivo ignoran mayúsculas y minúsculas;
   - rutas `.mbproj` con `/`;
   - `SpecialFolder` para la configuración.
4. **El motor MMC se prueba sin hardware**: un `IMmcTransport` simulado registra los CDB y responde con datos grabados de la unidad real.
5. **Dependencias nativas**: FFmpeg, que compilamos nosotros, y las de Avalonia (Skia, HarfBuzz, ANGLE en Windows). Todas existen para linux-x64.
6. **Versiones fijadas** (`Directory.Packages.props`), idénticas en ambos sistemas.

## 6. Interfaz de usuario

### 6.1 Estructura

Una sola ventana con la **barra de título nativa del sistema**. La barra propia se descartó por los problemas de mantenimiento con los gestores de ventanas de Linux. De arriba abajo:

1. **Panel LCD**, a todo el ancho.
2. **Cabecera del álbum**: campos de disco (título del álbum, intérprete, compositor, letrista, arreglista, mensaje y género). Funcionan también como valores por defecto heredables por las pistas.
3. **Tabla de pistas editable**, tipo hoja de cálculo.
   - Columnas por defecto: #, Título, Intérprete, Compositor, Duración y Origen.
   - Muestra al menos 5 filas y crece al agrandar la ventana. Hace scroll si no caben.
4. **Barra de acciones**:
   - Izquierda: `+ Agregar`, `⏏` y el toggle `Extra`.
   - Derecha: selector de velocidad y botón **● REC**.
5. **Barra inferior**: `⚙ Opciones` y estado de la unidad. El selector de tema no va aquí, para no confundirlo con REC.

### 6.2 Panel LCD

Contenido:
- **Línea de estado**: unidad, tipo de medio, CD-Text activado o desactivado, y velocidad.
- **Tiempo grande** `usado / capacidad`, por ejemplo `57:10 / 79:57`.
- **Álbum y artista.**
- **Regla de minutos** sobre la barra:
  - marcas menores cada 5 min y con número cada 10 min, en tamaño reducido;
  - **marca final** en la capacidad del disco, en minutos enteros ("79 min");
  - en Mini CD la escala se adapta: 0–24, con número cada 4 min.
- **Barra de llenado sólida.**
- **Línea inferior**: uso de CD-Text en %, pistas, pausa inicial, tiempo libre y **tiempo estimado** de quemado más verificación.

Estados:
- `NO DISC`: medidor gris contra 80:00 y REC desactivado.
- `CD-RW · BORRAR?`
- `DISCO NO UTILIZABLE`
- `OVER +m:ss`: la barra llena parpadea, aparece la línea de fin y REC queda desactivado.
- `CD-TEXT OVER`: el CD-Text supera el 100 % y **REC queda desactivado**.
- `REC nn% · 16x`
- `VERIFY nn%`, que termina en `VERIFY OK` o `VERIFY ERR n`.
- `INSERTA DISCO n/N` y `CIERRA LA BANDEJA`: durante las copias o la recarga para verificar.

### 6.3 Metadatos en la tabla

- **Herencia**: una celda vacía hereda el valor de la cabecera y se muestra en gris cursiva; un valor propio se muestra en estilo normal. Si se borra la celda, vuelve a heredar.
- **Selección múltiple** (Shift/Ctrl + clic): "Rellenar hacia abajo" (Ctrl+D), "Aplicar valor a selección…", "Copiar intérprete del álbum" y "Limpiar campo". Es una copia puntual.
- **Al quemar**, cada pista lleva su valor explícito en CD-Text, aunque lo haya heredado. Para no gastar espacio, un valor idéntico al de la pista anterior se codifica con el carácter TAB (0x09, "igual que el anterior") que prevé el formato CD-Text.
- **Toggle "Extra"** (apagado por defecto): muestra campos que no van al CD-Text, como año, comentario, sello y carátula. Sirven para escribir en los archivos originales y para el archivo de proyecto (§11).
- **Validación**: se marcan los caracteres fuera del juego elegido (§7.2).
- **Pistas**: se agregan arrastrando archivos o carpetas o con `+ Agregar`, y se reordenan arrastrando filas.

### 6.4 Selector de velocidad

- **Desplegable compacto** (`16x ▾`).
- Lista solo las velocidades que la unidad reporta **para el disco insertado**. Se vuelven a consultar cuando cambia el disco y se redondean (1199/75 = 15,99, que se muestra como 16x).
- Etiquetas: la más baja es "más seguro", la de por defecto "recomendado" y la más alta "máximo".
- Velocidad por defecto: 16x, o la más cercana por debajo.
- El tiempo estimado se muestra en el LCD.

### 6.5 Estilo visual "Hi-fi retro"

- Panel metálico, LCD con brillo, botón REC rojo y botones con relieve.
- **Oscuro (por defecto)** y **claro**. El LCD se ve igual en los dos temas.
- **Color del LCD** y **color de acento**: rojo por defecto, personalizables.
- Maquetas en `.superpowers/brainstorm/493-1796397230/content/`. `hifi-v3.html` es la última; el selector de velocidad es la variante C.

### 6.6 Opciones

- **Apariencia**: tema, color del LCD, color de acento, "restablecer colores" e idioma de la UI.
- **Quemado (valores por defecto)**: velocidad, pausa entre pistas, silencio inicial, ReplayGain, simulación, copias y verificación (activada).
- **CD-Text**: idioma del bloque y juego de caracteres (ISO-8859-1 o "solo ASCII").
- **Metadatos**: valores por defecto del toggle Extra.
- Se guardan en el `.json` portable.

## 7. Metadatos y CD-Text

### 7.1 Mapeo de tags a CD-Text

| CD-Text (pack) | Disco | Pista | ID3v2 | Vorbis (FLAC) | ASF (WMA) |
|---|---|---|---|---|---|
| TITLE (0x80) | Álbum | Título | TALB / TIT2 | ALBUM / TITLE | WM/AlbumTitle / Title |
| PERFORMER (0x81) | Artista del álbum | Artista | TPE2 / TPE1 | ALBUMARTIST / ARTIST | WM/AlbumArtist / Author |
| SONGWRITER (0x82) | — | Letrista | TEXT | LYRICIST | WM/Writer |
| COMPOSER (0x83) | — | Compositor | TCOM | COMPOSER | WM/Composer |
| ARRANGER (0x84) | — | Arreglista | TPE4* | ARRANGER | — |
| MESSAGE (0x85) | Mensaje | — | (editable) | — | — |
| GENRE (0x87) | Género | — | TCON → código | GENRE → código | WM/Genre → código |
| UPC/ISRC (0x8E) | UPC/EAN | ISRC | TSRC | ISRC | WM/ISRC |

- **Valor de disco**: el más común entre las pistas, y el usuario lo puede editar. Si falta el artista del álbum, se usa el artista común a todas las pistas.
- \* TPE4 significa "remixed by"; el mapeo exacto lo decide el builder.
- **GENRE** es un **código binario de 2 bytes** de la lista CD-Text, seguido de texto opcional. Hace falta una tabla que traduzca el texto del tag a ese código, con "sin definir" si no hay coincidencia. El texto original va como texto suplementario.
- **ISRC y MCN** también van en el subcanal Q, a través del cue sheet.
- **Pistas sin valor**: si un tipo de pack se usa para alguna pista, todas las pistas llevan una cadena para ese tipo, aunque sea vacía.

### 7.2 Codificación

- **Un bloque CD-Text.**
  - El código de idioma viene de Opciones: Español (0x0A) por defecto, independiente del idioma de la UI.
  - El juego de caracteres es **ISO-8859-1**, con la opción "solo ASCII", porque muchos estéreos de auto muestran mal los acentos.
- **Packs** de 18 bytes: 4 de cabecera, 12 de texto y 2 de CRC-16 invertido. Al final van los packs SIZE_INFO (0x8F).
- **Límite**: unos 253 packs de texto por bloque, aproximadamente 3 KB.
  - El uso se calcula en vivo y se muestra en %.
  - Por encima del 100 % **se bloquea REC** y se indica qué campos recortar.
- **Transliteración**: los caracteres que no caben en el juego elegido se transliteran ("ō" → "o") con un aviso en la celda.
- **Pruebas unitarias** contra packs de referencia de `cdrdao`/`cdrecord` y contra `libburn/doc/cdtext.txt`.
- **En el lead-in**, los packs se envían como R–W en modo **packed** (§9.4): cuatro packs por sector de 96 bytes, protegidos solo por su CRC. **No se aplica Reed-Solomon ni intercalado**, que pertenecen a los packs R–W del área de programa (CD+G).
  - Antes de programarlo se confirma contra MMC-3 Anexo J y el código de `cdrdao`/`cdrecord`.

## 8. Pipeline de audio

1. **Decodificar** con FFmpeg a PCM.
2. **Gapless**:
   - En MP3, FFmpeg recorta el encoder delay y el padding **solo si existe el encabezado LAME/Xing** y el decodificador recibe `pkt_timebase` y los datos laterales de skip-samples. El builder lo implementa así y lo prueba con muestras exactas.
   - Los MP3 sin encabezado LAME y los WMA no traen esa información y se aceptan tal cual.
3. **Ruta bit-exacta**: si la fuente ya es 16 bit, 44,1 kHz y estéreo, y no se aplica ReplayGain, las muestras pasan sin tocar (sin remuestreo ni dither).
4. **Remuestrear** a 44 100 Hz con `libswresample` en alta calidad, solo cuando hace falta.
5. **Canales**: mono se duplica a estéreo y multicanal se mezcla a estéreo.
6. **ReplayGain** (opcional, apagado por defecto):
   - Modo álbum o modo pista.
   - Usa los tags RG si existen; si no, lo calcula con **EBU R128 implementado en la app**, porque la compilación mínima no incluye `libavfilter`.
   - Limita la ganancia por pico.
7. **Cuantizar a 16 bit** con dither TPDF cuando la fuente tiene más resolución o hubo procesamiento. La semilla es fija por proyecto, así que volver a quemar el mismo proyecto produce el mismo audio.
8. **Continuidad**: entre pistas que se tocan sin pausa, el estado del resampler y del dither **continúa** de una pista a la siguiente, sin reiniciarse, para no meter clics en los límites.
9. **Ajustar a sectores** (2352 bytes = 588 muestras estéreo):
   - Sin pausa entre pistas, el audio forma un flujo continuo y los límites de pista se redondean al sector más cercano.
   - Con pausa, cada pista se completa con silencio hasta el límite de sector.

Antes de quemar se genera una **imagen PCM temporal** completa en `Path.GetTempPath()`, de unos 800 MB para 80 min:
- garantiza un flujo constante hacia la unidad;
- la reutilizan la verificación y las copias;
- se borra al terminar o al cerrar la app;
- antes de generarla se comprueba que haya espacio libre.

## 9. Quemado

### 9.1 Detección de unidad y disco

- Las unidades y sus eventos de conexión y desconexión salen de `IDriveWatcher` (en Windows, `MsftDiscMaster2`).
- Todo lo demás lo resuelve el motor MMC compartido:

| Dato | Comando MMC |
|---|---|
| Soporte de CD-Text | GET CONFIGURATION, feature 002Eh: SAO=1 y R-W=1. Además, se confirma que MODE SELECT de la página 05h acepta SAO con datos de lead-in. Si no, el CD-Text se desactiva y se avisa. |
| Cambio de disco | GET EVENT STATUS NOTIFICATION; si no está disponible, sondeo de TEST UNIT READY cada ~2 s |
| Tipo de medio | Perfil actual de GET CONFIGURATION: 0x0009 CD-R, 0x000A CD-RW |
| Estado | READ DISC INFORMATION: en blanco, con datos o cerrado |
| Capacidad | READ ATIP / READ DISC INFORMATION: "Last Possible Lead-out Start Address" y comienzo del lead-in. Se compara con los 359 843 sectores de IMAPI2 como referencia; pueden diferir. |
| Velocidades | GET PERFORMANCE (Write Speed Descriptors) o, si falla, la página de modo 2Ah. Se consultan por cada disco. |

- Si hay varias grabadoras, se elige desde Opciones o haciendo clic en la línea de la unidad.

### 9.2 Layout del disco (Red Book)

- **Pregap obligatorio** de la pista 1: 2 s (150 sectores, index 0).
- **Silencio inicial**: 3 s por defecto, configurable entre 0 y 10 s.
  - Se graba como silencio digital **dentro del index 1 de la pista 1**, porque los reproductores saltan el index 0 y tardan en quitar el silenciado de salida.
  - Se suma al tiempo total.
- **Pausa entre pistas**: **0 s por defecto**, porque en álbumes completos los archivos ya traen sus silencios. Se puede fijar una pausa global o una por pista; cuando hay pausa, se graba como pregap con index 0 en silencio.
- **Límites**: máximo 99 pistas y mínimo 4 s por pista. Si no se cumplen, se avisa y REC queda bloqueado.
- El disco **se cierra** siempre (SAO).

### 9.3 Opciones de quemado

- **Velocidad**: §6.4. Se aplica con SET CD SPEED.
- **Simulación (Test Write)**: bit Test Write de la página 05h. Al terminar, se comprueba con READ DISC INFORMATION que el disco **sigue en blanco**; el resultado nunca se deduce solo del código de retorno.
- **Copias**: N copias. Tras cada copia se expulsa el disco y se pide el siguiente. Si la bandeja no se cierra sola, se muestra `CIERRA LA BANDEJA`.
- **Protección contra buffer underrun**: bit BUFE, activado si la unidad lo soporta.
- **OPC**: SEND OPC INFORMATION antes de escribir, si la unidad lo soporta.
- **Borrado de CD-RW**: BLANK de tipo "minimal", con confirmación.
- **Verificación**: activada por defecto (§9.5).
- **Durante el quemado**:
  - PREVENT ALLOW MEDIUM REMOVAL bloquea la bandeja;
  - la edición queda bloqueada;
  - se puede cancelar, con un aviso de que un CD-R quedará inutilizable.

### 9.4 Escritura SAO con CD-Text (riesgo técnico principal)

La misma secuencia sirve para Windows (v1) y Linux (port); solo cambia el transporte. Basada en MMC-6 y en el comportamiento de `cdrdao`/`cdrecord`:

1. Obtener acceso exclusivo (`AcquireExclusive`), TEST UNIT READY y READ DISC INFORMATION para confirmar que el disco está en blanco.
2. READ ATIP, para obtener el LBA de inicio del lead-in.
3. SET CD SPEED. Opcionalmente, SEND OPC INFORMATION.
4. MODE SELECT, página 05h: Write Type = SAO, Test Write si se pidió, BUFE.
5. **SEND CUE SHEET**, generado a partir del `DiscLayout`:
   - entrada de lead-in con **data form 41h** si hay CD-Text (00h si no);
   - pistas con index 0 e index 1;
   - ISRC y MCN;
   - lead-out.
6. **WRITE(10) del lead-in** (solo si hay CD-Text):
   - empieza en el LBA de lead-in del ATIP, que es negativo;
   - **repite los packs de CD-Text en ciclo hasta llenar el lead-in**, en sectores de 96 bytes R–W packed;
   - es obligatorio cuando el cue sheet declara 41h.
7. **WRITE(10) del pregap** de la pista 1: 150 sectores de silencio, desde LBA −150.
8. **WRITE(10) del área de programa**, en sectores de 2352 bytes desde LBA 0. Cada bloque cabe en `MaxTransferBytes` (≤ 64 KB, unos 27 sectores). READ BUFFER CAPACITY sirve para controlar el ritmo y mostrar el progreso.
9. **SYNCHRONIZE CACHE**, con un timeout largo, mientras la unidad escribe el lead-out.
10. Liberar la bandeja y el acceso exclusivo.

- Los errores se interpretan con REQUEST SENSE (SK/ASC/ASCQ) y se traducen a mensajes claros.
- Los timeouts son por comando: cortos para las consultas y largos para SYNCHRONIZE CACHE y BLANK.

**Respaldo en Windows**, si el spike demuestra que la unidad rechaza SAO por MMC sobre `IDiscRecorder2Ex`:
- (a) **`IRawCDImageCreator`**: IMAPI2 arma la TOC, P/Q, MCN, ISRC, índices y lead-out. La app solo aporta el CD-Text con `AddSubcodeRWGenerator` (R–W de 96 bytes por sector, con los dos bits altos en 0).
  - Hay que confirmar en el spike que el R–W cubre el lead-in y que se pueden expresar pregaps con index 0. Si el R–W solo cubre el área de programa, esta vía no sirve para CD-Text.
- (b) **`MsftDiscFormat2RawCD` con un flujo armado a mano**:
  - El flujo empieza en MSF 95:00:00, o se usa `WriteMedia2` con los sectores de lead-in.
  - La TOC del lead-in lleva las entradas A0, A1, A2 y las pistas, cada una repetida 3 veces; el lead-out ocupa al menos 6750 sectores.
  - Hay que probar los modos `IS_RAW` e `IS_COOKED`.
- Ambos respaldos se implementan detrás del mismo `IDiscBurner`.

**Plan B**, si todo falla: carpeta portable con `cdrdao` (§11.1).

**Primer hito: spike en Windows**, quemando un **CD-RW** de prueba con 3 pistas y CD-Text mediante el motor SAO sobre `IDiscRecorder2Ex`. Debe confirmar:
- que funciona **sin permisos de administrador**;
- que el CD-Text se puede leer, tanto con READ TOC formato 5 como en un reproductor real;
- que la simulación deja el disco en blanco;
- el tamaño máximo de transferencia que acepta el puente USB;
- cómo refrescar el medio después de escribir (§9.5).

El backend definitivo depende de este spike. UI, Core, Audio y Tags avanzan en paralelo.

### 9.5 Verificación después de quemar

Está activada por defecto, se ejecuta tras cada copia y usa solo el motor MMC compartido.

0. **Refrescar el medio**: muchas unidades siguen viendo el disco "en blanco" hasta recargarlo.
   - Primero: liberar el acceso exclusivo, hacer un bucle de TEST UNIT READY y leer la TOC.
   - Si la TOC no aparece: expulsar (START STOP UNIT) y pedir `CIERRA LA BANDEJA`, porque las unidades slim o USB pueden no cerrarla solas.
1. **TOC**: READ TOC formato 0. El inicio de cada pista y el del lead-out deben coincidir con el layout.
2. **CD-Text**: READ TOC/PMA/ATIP formato 5. Los packs deben coincidir con los enviados. Si la unidad no permite leerlos, el resultado es "no verificable", no un error.
3. **Audio**: READ CD (0xBE) en bloques de hasta `MaxTransferBytes` (≤ 64 KB, menos si se piden punteros C2), con punteros de error C2 si la unidad los ofrece (feature 001Eh).
   - **Desfase de lectura**: el disco empieza con silencio a propósito, así que el ancla es el **primer bloque no silencioso**. Su posición esperada se busca en una ventana de ±5 sectores, y el desfase encontrado se aplica a todo el disco.
   - Las pistas completamente en silencio se comprueban como silencio, sin calcular desfase.
   - Las muestras de los extremos que la unidad no puede leer por el desfase se excluyen.
   - **Comparación**: muestra a muestra contra la imagen PCM temporal, con un CRC32 por pista para el informe.
4. **Resultado**:
   - el LCD muestra `VERIFY OK` o `VERIFY ERR n`;
   - un informe por pista detalla los sectores distintos, los errores C2 y el estado del CD-Text;
   - si hay errores, sugiere bajar la velocidad o usar otro disco.
5. **Tiempo**: unos 3–5 min para 80 min de audio, sumado al estimado del LCD.

Se prueba con el transporte simulado, usando desfases, sectores alterados, errores C2 y pistas en silencio.

### 9.6 Notas para el port: Linux en WSL2 (no aplica a v1)

En v1, WSL solo se usa para compilar y probar los proyectos compartidos (§5.3).

Para el port, la unidad de referencia es USB y se puede pasar a WSL2 (Ubuntu 26.04) con **usbipd-win**:
- Instalación, `bind` (como administrador, lo hace el usuario) y `attach --wsl`.
- El kernel WSL 6.6.y trae `BLK_DEV_SR=y`, `CHR_DEV_SG=y`, `USB_STORAGE=m` y `USBIP_VHCI_HCD=m`, así que debería bastar con `modprobe usb-storage`; un kernel propio no hace falta salvo que esto falle.
- El usuario de WSL entra al grupo `cdrom`, y la UI se prueba con WSLg.
- Mientras la unidad está conectada a WSL, Windows no la ve.
- La implementación de Linux debe devolver los mismos valores que la de Windows para la misma unidad y el mismo disco.

## 10. Distribución y licencias

- **Artefacto v1**: `MusicBurner.exe` (win-x64, self-contained, single-file, con FFmpeg incrustado), de unos 40–80 MB.
- **linux-x64**: no se distribuye en v1. En el port será un single-file, con AppImage opcional.
- Al primer arranque aparece la advertencia de SmartScreen (ejecutable sin firmar). Se acepta.
- **Licencia de la app**: GPL-3.0-or-later.
- **Terceros**:
  - Avalonia (MIT) y CommunityToolkit.Mvvm (MIT);
  - TagLib# (LGPL-2.1);
  - FFmpeg: compilación LGPL-2.1+, sin `--enable-gpl` ni componentes nonfree; incluye su codificador FLAC para el ripeo;
  - LAME 3.100 (LGPL-2.0-or-later), compilado estáticamente dentro de `avcodec` para el MP3 del ripeo;
  - FFmpeg.AutoGen (MIT);
  - miniaudio (dominio público o MIT-0, a elección), compilada dentro de `mbaudio.dll` para la salida de audio del reproductor de CD;
  - SkiaSharp, HarfBuzzSharp y ANGLE (los que incluye Avalonia);
  - fuentes Inter, DSEG y la monoespaciada (OFL);
  - si se usa el Plan B, `cdrdao` (GPL-2.0-or-later).
- Todo queda listado en `THIRD-PARTY-NOTICES`.

## 11. Decisiones tomadas

1. **Plan B si fallan SAO por MMC y los respaldos de IMAPI2**:
   - se cede el ejecutable único y se distribuye una **carpeta portable** con `cdrdao` para Windows, invocado detrás de `IDiscBurner`;
   - **el CD-Text nunca se sacrifica.**
2. **Campos "Extra"** (año, comentario, sello, carátula y otros tags que no van al CD-Text). Sirven para dos cosas:
   - **Escribir en los archivos originales**: el botón "Guardar tags en archivos" pide confirmación y nunca actúa de forma automática. Escribe los cambios de CD-Text y los Extra en el formato nativo de cada archivo: ID3v2 en la versión existente, Vorbis o ASF.
   - **Archivo de proyecto** (punto 3).
   - **Carátula (arte)**: con Extra, la cabecera del álbum muestra una miniatura (la imagen elegida o, si no hay, la carátula incluida en la primera pista) con "Agregar arte…" (JPEG/PNG) y "Quitar". Las pistas heredan el arte del álbum salvo que tengan una propia (celda con "…" y "×"). "Guardar tags en archivos" escribe la carátula efectiva como portada frontal solo donde cambió; "Quitar" la elimina de las pistas que heredan; sin arte definido, las imágenes de los archivos no se tocan. Se avisa si la imagen pesa más de 5 MB; una imagen que no es JPEG/PNG se rechaza (al elegirla y al guardar los tags), porque se incrustaría tal cual. La confirmación de "Guardar tags en archivos" lista las imágenes que se leerán. Nunca forma parte del CD-Text ni del disco. El `.mbproj` guarda la ruta en `discCover` (opcional) y la carátula propia de cada pista en su Extra `Cover`, ambas como las rutas de origen.
   - El envío a MusicBrainz se eliminó (§2).
3. **Archivo de proyecto `.mbproj`** (JSON):
   - guarda las rutas de los archivos (relativas al proyecto cuando es posible), el orden, los metadatos de disco y de pista (incluido qué valores son heredados y cuáles propios), las pausas por pista, las opciones de quemado del disco y la semilla del dither;
   - acciones: Nuevo, Abrir, Guardar y Guardar como;
   - si falta un archivo, la fila se marca y se ofrece "Buscar…";
   - un `.mbproj` puede venir de otra persona, así que al abrirlo se trata como entrada no confiable:
     - las rutas se resuelven y se comprueban antes de tocar ninguna;
     - se rechazan las rutas de dispositivo (`\\.\`, `\\?\`);
     - si hay rutas a otros equipos (UNC fuera del recurso compartido que contiene el proyecto), se pregunta antes de acceder, nombrando esos equipos, porque Windows se conecta a ellos con la sesión del usuario (hash NTLM);
     - se rechazan los proyectos con más de 99 pistas;
     - el silencio inicial, las pausas y la pausa por defecto se limitan a 0–10 s, y las copias a 1–99.
4. **Licencia**: GPL-3.0-or-later, con `LICENSE` y `THIRD-PARTY-NOTICES` (§10).
5. **Idioma de la UI**: español e inglés, localizable desde el inicio con `.resx` y sin textos fijos en las vistas.
   - Por defecto, español si la cultura del sistema es `es-*` e inglés en los demás casos; se puede cambiar en Opciones.
   - El idioma del bloque CD-Text es independiente (§7.2).
6. **Motor de quemado**: SAO por MMC sobre el transporte de IMAPI2 en Windows. Es decisión del usuario, tomada tras la revisión independiente.
7. **Pausa entre pistas**: 0 s por defecto. Decisión del usuario.
8. **MusicBrainz**: se elimina de v1. Decisión del usuario.

## 12. Decisiones que quedan al builder

- Forma del interop COM con IMAPI2: clásico o `[GeneratedComInterface]`.
- Cómo se carga FFmpeg desde el single-file (§5, opciones a o b) y el origen de sus binarios: compilación propia (preferida) o binarios LGPL de confianza con hash verificado.
- Ventana exacta de búsqueda del desfase y reintentos de lectura en la verificación.
- Implementación de EBU R128.
- Tabla de transliteración y tabla de códigos de género.
- Fuente monoespaciada concreta para el LCD.
- Diseño exacto del panel de Opciones, en estilo hi-fi.

## 13. Ejecución (instrucción del usuario)

- **Desarrollo en paralelo**, todo lo posible, con subagentes del mismo modelo que el agente principal (Claude Opus 5.5).
- Cada flujo trabaja en su propio proyecto o carpeta, para que dos subagentes nunca editen los mismos archivos.
- Primero se fijan los contratos en un paso secuencial corto: el modelo de `Core`, las interfaces de §5.1 y `DiscLayout`.
- **Flujos paralelos**, una vez fijados los contratos:
  1. Transporte de Windows (`IDiscRecorder2Ex`), `IDriveWatcher` y **spike de quemado**. Es el único flujo que toca la unidad física.
  2. Motor MMC: consultas, cue sheet, escritura SAO y BLANK, con transporte simulado.
  3. Codificador CD-Text, `DiscLayout` y verificación (lógica pura y transporte simulado).
  4. Pipeline de audio con FFmpeg y su script de compilación nativa.
  5. Tags y archivo de proyecto.
  6. UI en Avalonia (tema hi-fi, LCD, tabla, opciones, i18n) contra implementaciones simuladas.
- **Hardware**: solo un agente usa la unidad a la vez, y los pasos con discos físicos necesitan al usuario presente (cambiar discos, cerrar la bandeja, probar en un reproductor).
- El agente principal integra los flujos, compila y prueba en Windows (más los proyectos compartidos en Linux/WSL) y revisa cada entrega.
- Antes de empezar hay que inicializar un repositorio git, para trabajar con ramas o worktrees por flujo.
- Las revisiones independientes las hace un subagente de **Claude Fable 5.2**.

## 14. Hallazgos en hardware real (2026-12-04)

- **GU90N y simulación:** la unidad sí respeta Test Write en SAO, pero después de simular reporta un disco "cerrado" con TOC fantasma y lecturas ilegibles hasta que el disco se expulsa y se vuelve a insertar. La app ya no juzga una simulación sin observar la descarga del disco y comprobar que se reinsertó el mismo disco.
- **Tras un quemado real** la unidad/Windows puede expulsar el disco; la verificación se detiene ("sin disco"), pide reinsertarlo y verifica una vez más.
- **Primer quemado real** (álbum de 8 pistas, 10x, SAO + CD-Text): verificación bit a bit OK, CD-Text OK, desfase de lectura −132 muestras.
- **Control exclusivo:** con un CD-R en blanco el Explorador retiene el volumen; se intenta primero sin forzar y, si nadie lo posee, se fuerza.
- **Prueba en reproductor de auto** (radio de fábrica básico, Renault Sandero 2018): suena bien y muestra al instante el intérprete y los títulos de pista del CD-Text. El álbum aparece como "Sin nombre" y otro campo como "Root". El título del álbum sí está grabado (pack 0x80, pista 0, verificado por relectura). La radio usa la misma interfaz que para CDs MP3: "Root" es el nombre de la carpeta raíz, y el álbum parece venir solo de tags ID3. Se trata como limitación del reproductor, sin cambios en el codificador. Pendiente: confirmarlo con un CD comercial con CD-Text en esa radio. Segunda ronda (2026-12-05), todas con el modo de compatibilidad experimental activo (álbum también en MESSAGE, sin TAB) y solo ASCII: idioma español, inglés y sin definir, y una con el nombre del álbum también en compositor, letrista, arreglista y mensaje. En las cuatro el álbum sale "Sin Album": la radio no muestra ningún campo de disco del CD-Text. Se confirma como limitación del reproductor. El modo de compatibilidad no aportó nada y se retiró de la app.
- **Lentitud de READ TOC formato 5 en la GU90N** (~8 s): en el auto el CD-Text aparece sin demora, lo que apunta al firmware de la unidad y no al disco.
- **Reproductor de CD (2026-12-06)**, prueba con el usuario presente, exe de `73df94b`: un álbum quemado y verificado (CD-Text 22/22 packs en la primera lectura) y luego reproducido en la GU90N. Según el usuario funcionó todo: "¿Escuchar ahora?", Intro scan, Across changes, transporte, atajos, CD-Text al pausar, cambio de auriculares a altavoces y expulsión con el botón físico. El log `--diag` no registra ninguna alerta del reproductor durante la escucha (sin `BUF`, `LECTURA LENTA`, `ERR LECTURA` ni `SIN SALIDA DE AUDIO`). La expulsión física se registró como `DiscLost`. Falta probar el `.exe` en una máquina Windows limpia y medir la velocidad de lectura real alcanzada con 706 kB/s.

## 15. Futuro (fuera de v1)

- **MusicBrainz (petición del usuario, 2026-12-05):** la **búsqueda** por Disc ID llegó con el ripeo (2026-12-07, solo lectura; ver `2026-12-06-cd-rip-design.md` §6.4). El **envío** de Disc IDs sigue pendiente. Propuesta original: recuperar una integración opcional con MusicBrainz, solo para álbumes de un mismo artista. Quedan fuera las recopilaciones y los CDs de música variada. Hacerlo responsable del envío es decisión del usuario: la app avisa, pero no impide subir un CD que no corresponda. Por definir antes de diseñarlo:
  - Qué incluye: buscar metadatos por Disc ID, enviar Disc IDs o ambos.
  - Cómo autenticarse.
  - Cómo afecta la TOC de un CD quemado (ver §2).
