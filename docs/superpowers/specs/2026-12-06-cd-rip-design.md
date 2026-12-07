# MusicBurner — Ripeo de CD: documento de diseño

Fecha: 2026-12-06 · Estado: borrador para aprobación · Complementa a `2026-12-04-musicburner-design.md` (el "spec principal") y a `2026-12-06-cd-player-design.md` (el "spec del reproductor").

## 1. Intención

Añadir el **ripeo de CDs de audio** a MusicBurner. El usuario lo quiere para **archivar sus CDs**:
- en **FLAC**, para conservar la calidad completa;
- o en **MP3**, como copia para llevar (un formato por ripeo);
- en una carpeta por **artista** con una subcarpeta por **álbum**.

Un archivo solo sirve si la copia es fiel. Por eso el ripeo **corrige el desfase de lectura y lee cada pista dos veces** para detectar errores. No necesita internet para eso (enfoque B de §4). Los nombres salen primero de **MusicBrainz** y, si no hay resultado, del CD-Text o de lo que escriba el usuario.

El ripeo deja de ser un no-objetivo (§2 del spec principal).

## 2. Objetivos, no-objetivos y anti-objetivos

**Objetivos**
- Ripear cualquier disco con al menos una pista de audio CD-DA (prensado, CD-R, CD-RW). En un disco mixto (CD-Extra), solo sus pistas de audio.
- Formatos: **FLAC** o **MP3**, **uno por ripeo** (usuario), con **calidad seleccionable** (§5.4).
- **Lectura segura sin internet**: corrección del desfase de lectura y doble lectura con comparación. Cada pista termina como "lecturas coinciden" o como **sospechosa**.
- **Nombres**: búsqueda en MusicBrainz por Disc ID, con selector si hay varias coincidencias. Si no hay coincidencia, sin conexión o el usuario elige "Ninguna", se **rellenan automáticamente con el CD-Text** del disco (artista, álbum y títulos de pista; usuario). Lo que falte se escribe a mano. Siempre editables antes de ripear.
- **Carátula** desde el Cover Art Archive cuando MusicBrainz la tiene. Si no, el usuario puede elegir una imagen.
- Estructura de carpetas `Base\Artista\Álbum\` y un **log del ripeo** en una carpeta junto a la app, no en la carpeta del ripeo (usuario, §6.6).

**No-objetivos**
- **AccurateRip** o cualquier otra verificación en línea de las pistas (enfoque C de §4). Puede llegar después, junto con otras funciones de red.
- **Enviar** nada a MusicBrainz (Disc IDs, ediciones). La búsqueda es solo de lectura. La restricción de §15 del spec principal (solo álbumes de un artista) era sobre el envío; la búsqueda acepta recopilaciones.
- Detectar el desfase de lectura de la unidad automáticamente. Es un número en Opciones (§5.4).
- Pistas ocultas en el pregap de la pista 1 (HTOA), detección de índice 0 o de pausas, archivos de imagen (`.cue`/`.bin`), CD+G, de-énfasis.
- Otros formatos (WAV, ALAC, Opus, AAC) y ajustes de calidad por formato en la interfaz.
- Ripear con varias unidades a la vez, o ripear mientras se reproduce o se quema.
- Normalización, ReplayGain o cualquier proceso del audio. Las muestras salen tal como se leyeron.

**Anti-objetivos**
- **Declarar buena una pista que no lo es.** Una pista con lecturas que no coinciden o sectores ilegibles se marca sospechosa en la tabla, en el LCD y en el log, nunca en silencio.
- **Perder o sobrescribir archivos sin avisar.**
- **Enviar datos del usuario** a internet más allá del Disc ID y la consulta necesaria (§6.4).
- Añadir ejecutables externos, instalación o una dependencia con licencia GPL o no libre.
- Que el ripeo interfiera con el proyecto de Burn o con un quemado.

## 3. Restricciones

Las del spec principal (§3) y las del spec del reproductor (§3), en particular:
- Un único `.exe` portable, sin permisos de administrador.
- Todo acceso a la unidad pasa por `IMmcTransport` (IMAPI2 `IDiscRecorder2Ex` en Windows).
- Solo `Platform.*` usa APIs del sistema operativo. El código compartido se compila y prueba también en Linux. `HttpClient` y FFmpeg son multiplataforma.
- FFmpeg sigue siendo LGPL: el script de compilación comprueba que no se activa nada GPL ni no libre.
- Una sola unidad física (GU90N): las pruebas con hardware necesitan al usuario presente. READ TOC formato 5 (CD-Text) tarda ~8 s en la GU90N.

## 4. Enfoques considerados

**Nivel de seguridad de la lectura** (elegido por el usuario):

| Enfoque | Resultado |
|---|---|
| A. Lectura simple: una pasada con los reintentos del reproductor, sin corregir el desfase | Descartado: rápido, pero los archivos no son idénticos byte a byte al CD y un error silencioso de la unidad no se detecta. |
| **B. Desfase corregido + doble lectura**, sin internet | **Elegido.** Confianza real sin red. Coste: un ripeo tarda aproximadamente el doble. |
| C. Comprobación en línea con AccurateRip | Descartado por ahora: primera dependencia de red para la lectura, y los discos que no están en la base de datos no tienen veredicto. Puede añadirse después. |

**Origen de los nombres** (elegido por el usuario): **MusicBrainz primero; si no hay datos, el CD-Text rellena artista, álbum y pistas; lo que falte, escritura manual**. La alternativa de solo escritura manual se descartó.

**Dónde vive el ripeo** (elegido por el usuario con mockup):

| Enfoque | Resultado |
|---|---|
| **A. Tercer modo: Burn / Play / Rip** | **Elegido.** El ripeo tiene controles y progreso propios, y no debe coincidir con la reproducción. |
| B. Botón "Ripear" dentro del modo Play | Descartado: mezcla escucha y edición de nombres en la misma pantalla. |

**Cómo se codifica** (decisión propia, el usuario la puede corregir):

| Enfoque | Resultado |
|---|---|
| **A. FFmpeg codifica los dos formatos**: se activa su codificador FLAC y se compila LAME (libmp3lame, LGPL) dentro de su build | **Elegido.** La app ya carga FFmpeg (FFmpeg.AutoGen), así que no hay una biblioteca nativa nueva que cargar. Todo sigue en LGPL. Coste: una biblioteca más en el script de FFmpeg y ~0,5 MB más. |
| B. libFLAC y libmp3lame en una DLL propia, como el shim de miniaudio | Descartado: más código nativo y dos bibliotecas más que mantener, sin diferencia audible ni medible. El FLAC de FFmpeg es igual de sin pérdidas y su MP3 *es* LAME. |

## 5. Interfaz (modo Rip)

### 5.1 Estructura

```
┌ LCD ─────────────────────────────────────────────────┐
│ RIP · TRACK 04   READ 2/2 · 62%   ●   DISC 47:12 · 12 │
│ Artista — Título de la pista 4           ETA 11:40    │
│ ▕██████████░░░░░░░░░░░░░░░░▏  (barra = disco)         │
└──────────────────────────────────────────────────────┘
 [Burn] [Play] [Rip]
 [carátula] Artista del álbum [______]  Año [____]
            Álbum             [______]  Género [____]
            (MusicBrainz ✓ · UK 1994 CD · 2 coincidencias) [Cambiar…]
 #   Título          Artista      Duración   Estado
 3   Título 3        Artista      03:41      ⚠ sospechosa
 4   Título 4        Artista      05:02      ● lectura 2 · 62%
 (●) FLAC ( ) MP3  [Nivel 8 ▾]  [D:\Música\Artista\Álbum\ …]   [Buscar de nuevo] [Expulsar] [Detener] [RIP]
 Opciones · Proyecto                    GU90N · desfase de lectura (Opciones) · CD de audio, 12 pistas
```

- **Selector Burn / Play / Rip**: se bloquea mientras se quema, borra, verifica **o ripea**.
- **Cabecera del álbum**: carátula, artista del álbum, álbum, año, género; todos editables. Una etiqueta indica el origen: `MusicBrainz ✓` (con país, año y formato de la edición elegida y el número de coincidencias), `CD-Text`, `MusicBrainz: sin coincidencia`, `Sin conexión`, `MusicBrainz ocupado` o `Manual`. Si MusicBrainz no dio datos y el CD-Text sí, la etiqueta dice `CD-Text` y añade el motivo (`MusicBrainz: sin coincidencia · CD-Text`, `Sin conexión · CD-Text` o `MusicBrainz ocupado · CD-Text`). "Cambiar…" vuelve a abrir el selector de ediciones. Pulsar la carátula permite elegir una imagen o quitarla.
- La cabecera también tiene la casilla **Recopilación** y los campos **Disco N de M** (§5.3).
- **Tabla**: #, título, artista, duración, estado. Título y artista editables. El artista de pista se muestra solo si difiere del artista del álbum, o siempre en recopilaciones (decisión del builder). Las pistas de datos aparecen atenuadas con "Datos" y no se ripean.
- **Casillas de pista**: no hay. Se ripea el disco entero (decisión propia: el objetivo es archivar).
- **Estado por pista**: `en espera`, `lectura 1 · N%`, `lectura 2 · N%`, `relectura N/3`, `codificando`, `✓ lecturas coinciden`, `⚠ sospechosa` (con un tooltip: cuántos sectores difieren o son ilegibles), `cancelada`.
- **Barra de acciones**: selector de formato FLAC / MP3 (uno solo), desplegable de calidad del formato elegido (§5.4), carpeta base con botón "…", "Buscar de nuevo", Expulsar, Detener y **RIP**. REC, Añadir y Extra no aparecen.
- **LCD en Rip**: pista, pasada y porcentaje, indicador ● mientras lee, duración del disco y número de pistas, artista y título de la pista en curso, tiempo restante estimado y una barra de progreso del disco entero. Al terminar: `RIP OK · 12/12` o `RIP · 11 OK · 1 ⚠`.
- Todos los textos nuevos, en español e inglés.

Selector de ediciones (cuando MusicBrainz devuelve más de una):

```
 ● Álbum — Artista · UK · 1994 · CD · Sello A · carátula ✓
 ○ Álbum — Artista · US · 1995 · CD · Sello B
 ○ Ninguna (escribir los nombres)
```

### 5.2 Flujo

1. **Entrar en Rip** con un disco de audio: se detiene la reproducción si la hay. La app lee el TOC, calcula el Disc ID y lanza la búsqueda en MusicBrainz (si está activada en Opciones). En paralelo lee el CD-Text (~8 s en la GU90N).
2. **Resultado de la búsqueda**:
   - una coincidencia: rellena la cabecera y la tabla y descarga la carátula;
   - varias: abre el selector; "Ninguna" pasa al caso siguiente;
   - ninguna, sin conexión, búsqueda desactivada o "Ninguna" en el selector: se rellenan automáticamente con el CD-Text, si existe, el artista del álbum (PERFORMER del disco), el álbum (TITLE del disco), el título y el artista de cada pista (TITLE y PERFORMER de pista) y el género si lo trae. Si el CD-Text todavía no ha llegado (~8 s en la GU90N), la tabla muestra "Pista N" y se rellena al llegar, sin pisar lo que el usuario ya haya escrito. Sin CD-Text, queda con "Pista N" y la cabecera vacía.
   - Los datos de MusicBrainz tienen prioridad sobre el CD-Text. El usuario puede editar cualquier campo en cualquier momento antes de que se escriba el archivo de esa pista.
3. **RIP**: se validan los nombres y la carpeta (§5.3) y se comprueba el espacio libre (estimación según formato y calidad: FLAC ≈ 60 % del PCM; MP3 por su tasa, con VBR estimado por su tasa media). Luego se ripea pista a pista (§6.2).
4. **Detener**: termina la lectura en curso, borra los archivos a medio escribir de la pista en curso y conserva las pistas ya terminadas. El log registra la cancelación.
5. **Fin**: resumen en el LCD, log escrito, y el disco se expulsa si "Expulsar al terminar" está activado (la misma opción que el quemado).

**Disco insertado** mientras está en Rip: se repite el paso 1. Fuera de Rip, la regla de cambio automático a Play (spec del reproductor §5.3) no cambia: el usuario entra en Rip a mano.

**Disco no válido en Rip** (vacío, de datos, sin disco): el LCD muestra `NO ES CD DE AUDIO` o `NO DISC` y RIP queda desactivado.

### 5.3 Nombres de carpeta y archivo

- Álbum de un artista: `Base\<Artista del álbum>\<Álbum>\<NN> - <Título>.<ext>`.
- Recopilación: `Base\Various Artists\<Álbum>\<NN> - <Artista> - <Título>.<ext>`.
  - Lo decide la casilla **Recopilación** de la cabecera (decisión propia tras la revisión del builder). Se marca sola cuando MusicBrainz acredita la edición a "Various Artists" (artista con MBID `89ad4ac3-39f7-470e-963a-56509c546377`). Créditos con invitados ("Artista feat. X") **no** la marcan. El usuario la puede cambiar.
  - Con la casilla marcada, la carpeta es `Various Artists` aunque el campo de artista del álbum diga otra cosa.
- **Varios discos** (usuario, opción A): si la edición tiene más de un disco, se añade una subcarpeta por disco: `Base\<Artista>\<Álbum>\Disc <N>\<NN> - <Título>.<ext>` (en recopilaciones, igual bajo `Various Artists`). Un CD suelto no lleva subcarpeta. El número de disco y el total salen de MusicBrainz (posición del medio que coincide con el Disc ID) y se pueden editar en la cabecera (campos "Disco N de M", vacíos = un solo disco). Las etiquetas llevan disco N de M (`ExtraKeys.DiscNumber` ya existe; el total necesita su clave si no existe).
- `NN`: número de pista con dos dígitos.
- Valores vacíos: `Unknown Artist`, `Unknown Album`, `Track NN` (en el idioma de la interfaz: `Artista desconocido`, `Álbum desconocido`, `Pista NN`).
- **Saneado** (decisión propia): los caracteres que Windows no admite (`\ / : * ? " < > |` y de control) se cambian por `_`; se quitan los espacios y puntos finales; los nombres reservados (`CON`, `NUL`, `COM1`…) reciben un `_` al final; cada componente se recorta para que la ruta completa no pase de 240 caracteres. Las mismas reglas se aplican en Linux, para que una colección sea portable.
- **Archivos existentes** (decisión propia): si alguno de los archivos que se van a escribir ya existe, se pregunta una vez antes de empezar: "Sobrescribir" o "Cancelar". Nunca se sobrescribe sin preguntar.
- Ripear el mismo disco otra vez en el otro formato escribe en la misma carpeta del álbum, con otra extensión: no hay conflicto de nombres.
- **Nombre temporal**: cada pista se escribe primero como `<stem>.part<ext>` en la carpeta del álbum (por ejemplo `01 - Título.part.flac`) y se renombra al nombre final al terminar (§6.3). Detener o perder el disco borra el de la pista en curso. Un cierre brusco (proceso terminado, corte de luz) puede dejar archivos `*.part.flac` / `*.part.mp3`: están incompletos o sin etiquetas, nunca se renombran y se pueden borrar a mano.

### 5.4 Opciones

Nueva sección **Ripeo**, guardada en el `.json` portable:
- **Carpeta base**: por defecto la carpeta Música del usuario. También se cambia desde la barra de acciones y se recuerda.
- **Formato**: FLAC (por defecto) o MP3, uno solo. También en la fila de selectores del LCD (cara Rip); se recuerda.
- **Calidad FLAC**: nivel de compresión 0 a 8, por defecto 4 (pedido del usuario). Todos son sin pérdidas: el nivel solo cambia el tamaño y el tiempo de codificación.
- **Calidad MP3** (decisión propia sobre las opciones; el usuario pidió que sea seleccionable):
  - modo **CBR** (por defecto, pedido del usuario) con 128, 160, 192, 224, 256 o 320 kbps, por defecto **192**;
  - o modo **VBR** con calidad V0 a V9, por defecto V0 (~245 kbps).
- La calidad se elige en Opciones y también en el desplegable del LCD (cara Rip), que muestra las opciones del formato elegido. Se recuerda por formato: al cambiar de formato vuelve la calidad guardada de ese formato.
- **Desfase de lectura** en muestras: 0 por defecto, de −3000 a +3000. Con un texto de ayuda: "Busca tu unidad en la lista de desfases de AccurateRip". Un valor por unidad, guardado con el nombre de producto de la unidad (decisión propia), porque cada modelo tiene el suyo.
- **Buscar en MusicBrainz automáticamente**: activado por defecto.

## 6. Diseño técnico

### 6.1 Componentes

| Pieza | Proyecto | Qué hace |
|---|---|---|
| `CdAudioReader` | `Optical` (existe) | Lectura de sectores CD-DA con reintentos, C2 opcional y tiempo máximo de bloqueo. Se reutiliza sin cambios de comportamiento. |
| `DiscToc`, `DiscContentReader` | `Optical` (existen) | TOC (formato 0) y CD-Text. |
| `DiscId` | `Core` (código puro) | Disc ID de MusicBrainz a partir del TOC (§6.4). |
| `SecureTrackRipper` | `Optical` | Para una pista: lee con corrección del desfase, primera y segunda pasada, relecturas de los tramos que difieren y veredicto. Entrega el PCM final (archivo temporal) y un informe. Se prueba sin hardware. |
| `RipSession` | `Optical` o `App/Services` | Orquesta el disco: pistas en orden, codificación, etiquetas, log, cancelación, progreso. |
| `IAudioEncoder` + `FfmpegEncoder` | `Audio` | Codifica PCM 44 100 Hz / 16 bits / estéreo a FLAC o MP3 en un archivo, con la calidad elegida. |
| `MusicBrainzClient`, `CoverArtClient` | `Core` o un proyecto nuevo `MusicBurner.Metadata` (decisión del builder) | Búsqueda por Disc ID, descarga de la carátula. `HttpClient` + `System.Text.Json`, sin bibliotecas nuevas. |
| `RipNaming` | `Core` (código puro) | Rutas y nombres de §5.3. |
| `TagWriter` | `Tags` (existe) | Etiquetas y carátula en el FLAC (Vorbis comments) y el MP3 (ID3v2). |
| `RipViewModel` y cambios de vista | `App` | Modo Rip, LCD, cabecera, tabla, selector de ediciones, opciones. `AppMode` gana `Rip`. |

### 6.2 Lectura segura

- **Pasadas**: para cada pista, la **lectura 1** calcula una suma (CRC32 u otra rápida) por bloque de lectura y no guarda el audio. La **lectura 2** guarda el audio en un archivo temporal y compara la suma de cada bloque con la de la lectura 1.
- **Bloques que difieren**: se releen, hasta **3 relecturas** por bloque. En cuanto una relectura coincide con una de las lecturas anteriores, hay dos lecturas iguales: se usa ese contenido y el bloque queda resuelto. Si tras 3 relecturas no hay dos iguales, se usa la última lectura y la pista queda **sospechosa** (decisión propia).
- **C2**: si la unidad informa de errores C2 (feature 001Eh, como en la verificación), un bloque con C2 cuenta como diferente aunque las sumas coincidan.
- **Sectores ilegibles** tras los reintentos de `CdAudioReader`: se escribe silencio en ellos y la pista queda **sospechosa**.
- **Caché de la unidad**: una relectura justo después de leer el mismo sector puede salir de la caché de la unidad y no del disco. Antes de cada relectura y entre la lectura 1 y la 2 de una pista, el builder debe forzar la lectura del disco: leer fuera de la caché (FUA en READ CD si la unidad lo admite) o leer antes una zona lejana del disco que vacíe la caché. Cuál, según medidas en la GU90N.
- **Velocidad**: máxima de la unidad (decisión propia: la unidad baja sola ante errores). Al salir de Rip se restaura como hace la verificación.
- **Corrección del desfase**: la pista se lee desplazada el número de muestras de Opciones, con la convención de AccurateRip/EAC (el valor publicado para una unidad se introduce tal cual). Hace falta leer un sector extra antes o después de cada pista. En el inicio de la pista 1 y el final de la última, las muestras que caen fuera del área legible (lead-in, lead-out) se rellenan con ceros: no se lee más allá del lead-out.
- **Límites de pista**: cada archivo va del índice 1 de su pista al índice 1 de la siguiente (la pausa queda al final de la pista anterior), como en el reproductor (§5.2 de su spec). En un CD-Extra, la última pista de audio termina 11 400 sectores antes de la pista de datos (`DiscToc.MixedModeGapSectors`).
- **Codificación**: la pista *n* se codifica mientras se lee la *n+1* (decisión del builder si no compensa).

### 6.3 Codificación (FFmpeg)

- Cambios en `native/ffmpeg/build-win-x64.sh`:
  - `--enable-encoder=flac,libmp3lame --enable-libmp3lame --enable-muxer=flac,mp3`;
  - LAME 3.100 (versión fijada, descarga verificada por SHA-256 como FFmpeg) compilado como biblioteca estática dentro de `avcodec`;
  - la comprobación del script sigue exigiendo que `config.h` no active GPL, no libre ni GPLv3. `README.md` y `BUILDINFO` se actualizan.
- **FLAC**: `compression_level` según Opciones (0–8), 16 bits, estéreo.
- **MP3**: LAME. VBR: `AV_CODEC_FLAG_QSCALE` con `global_quality = V × FF_QP2LAMBDA`. CBR: `bit_rate` fijo. Cabecera Xing/LAME escrita por el muxer (el archivo de salida debe ser buscable).
- **Etiquetas**: el muxer no escribe metadatos; después de codificar, `TagWriter` escribe título, artista, álbum, artista del álbum, año, género, número de pista y total, y la carátula. FLAC → Vorbis comments + bloque PICTURE; MP3 → ID3v2 nuevo con la versión por defecto de TagLib#. Si MusicBrainz dio los IDs de edición y grabación, se guardan también como `MUSICBRAINZ_ALBUMID` / `MUSICBRAINZ_TRACKID` (decisión propia; necesita una clave nueva en `ExtraKeys` y su escritura en `TagWriter`).
- Se escribe primero a un nombre temporal en la misma carpeta, `<stem>.part<ext>` (por ejemplo `01 - Título.part.flac`), y se renombra al terminar, para no dejar archivos a medias con el nombre final. El temporal conserva la extensión de audio porque TagLib# elige el tipo de archivo por la extensión; por eso un cierre brusco puede dejar `*.part.flac` / `*.part.mp3` que parecen audio (incompletos o sin etiquetas, nunca renombrados; §5.3).
- El PCM de la pista que se está leyendo va a un archivo temporal en `%TEMP%` (`Path.GetTempFileName`, una pista cada vez, hasta ~850 MB para una pista de 80 min) y se borra al codificarla. La comprobación de espacio antes de RIP (§5.2 paso 3) incluye ese volumen: si es el mismo que el de la carpeta base, se suman la estimación de los archivos y el PCM de la pista más larga; si es otro, cada volumen debe tener lo suyo.
- `FfmpegLoaderTests` comprueba que los codificadores `flac` y `libmp3lame` están presentes y que la licencia sigue siendo LGPL.

### 6.4 MusicBrainz y Cover Art Archive

- **Disc ID**: el algoritmo publicado por MusicBrainz ("Disc ID Calculation"): SHA-1 sobre la primera pista, la última pista de audio, el desplazamiento del lead-out y 99 desplazamientos de pista (hex mayúsculas, LBA + 150), en Base64 con `+ / =` cambiados por `. _ -`. En un CD-Extra se excluye la pista de datos y el lead-out es el inicio de esa pista menos 11 400. Prueba con el ejemplo de esa página.
- **Consulta**: `GET https://musicbrainz.org/ws/2/discid/<id>?inc=artist-credits+recordings+labels&fmt=json`. Si no hay coincidencia exacta, una segunda consulta con `?toc=...` (búsqueda aproximada por duraciones) antes de rendirse; sus resultados se muestran en el selector, nunca se aceptan solos (decisión propia).
- **Reglas del servicio**: como máximo 1 petición por segundo. `User-Agent` = `MusicBurner/<versión>`, **sin contacto** (usuario, opción B: el proyecto aún no tiene una URL pública). Riesgo aceptado: MusicBrainz puede limitar más a clientes sin contacto. El valor sale de una sola constante, para añadir la URL `( <url> )` cuando exista. **Nunca** datos personales del usuario (ni correo ni nombre) en el `User-Agent` ni en la consulta.
- **Datos que salen**: solo el Disc ID o el TOC. Nada más del usuario.
- **Carátula**: `GET https://coverartarchive.org/release/<mbid>/front-500`. Si falla, sin carátula, sin error. Se guarda en un temporal para `TagWriter` y se borra al terminar.
- **Tiempo máximo** por petición: 10 s. Un error de red o un tiempo agotado se tratan como "Sin conexión". Un 429, un 503 (límite de peticiones) u otro 5xx significan que MusicBrainz está pero ocupado: la petición se repite una vez, tras el `Retry-After` del servidor (2 s si no lo manda, como máximo 5 s); si vuelve a contestar ocupado, la etiqueta dice "MusicBrainz ocupado". En los dos casos, un aviso de una línea en la etiqueta de origen, una línea en el registro de diagnóstico y escritura manual (o CD-Text). Sin diálogos de error. Motivo: el 2026-12-07 la búsqueda por TOC contestó 503 y la app mostró "Sin conexión" con la red funcionando.
- **Datos no confiables**: la respuesta se trata como entrada externa. Los campos se recortan a una longitud razonable y pasan por el saneado de §5.3 antes de convertirse en rutas.

### 6.5 Coordinación con la unidad

- El ripeo usa la unidad igual que el reproductor: transporte propio y `DriveMonitor` suspendido mientras lee (spec del reproductor §6.3), reanudado al terminar o detener.
- Entrar en Rip detiene la reproducción. Mientras se ripea, el selector de modo, REC y Expulsar quedan bloqueados (Expulsar se habilita con Detener).
- **Disco sacado** con el botón físico durante el ripeo: la lectura falla con "not ready"; se trata como Detener (§5.2) y el LCD muestra `NO DISC`.

### 6.6 Log del ripeo

Los logs **no** van a la carpeta del ripeo (usuario). Van a una carpeta junto a la app:
- `<carpeta del .exe>\Rip logs\<aaaa-MM-dd HHmmss> <Artista> - <Álbum>[ (Disc N)].log`, con el nombre saneado como en §5.3. Texto UTF-8, un archivo nuevo por ripeo.
- Si la carpeta del `.exe` no se puede escribir, se usa la misma alternativa que los ajustes portables (`SettingsStore`): `%APPDATA%\MusicBurner\Rip logs` (decisión propia).
- Opciones muestra la ruta de la carpeta de logs con un botón para abrirla (decisión propia).

Contenido:
- fecha, versión de la app, unidad y firmware, desfase usado, C2 sí/no, formato y calidad, carpeta de destino;
- Disc ID, origen de los nombres (MusicBrainz con el MBID de la edición, CD-Text o manual);
- por pista: rango de LBA, veredicto, número de relecturas, sectores con diferencias o ilegibles con su posición, CRC32 del audio final y archivos escritos;
- resumen y cancelación si la hubo.

### 6.7 Licencias

- **LAME** (libmp3lame): LGPL 2.0 o posterior. Se compila estáticamente dentro de la DLL de `avcodec`, que ya es LGPL y reemplazable. Se añade a `THIRD-PARTY-NOTICES.md` y a §10 del spec principal. Las patentes de MP3 expiraron en 2017.
- El codificador FLAC de FFmpeg es parte de FFmpeg (LGPL).
- MusicBrainz y Cover Art Archive: solo se consumen sus servicios web; los datos de MusicBrainz son CC0 y las imágenes conservan los derechos de sus autores (se usan para la copia personal del usuario).

## 7. Pruebas

- **Sin hardware**:
  - `DiscId`: el ejemplo de la página de MusicBrainz, un CD-Extra y un disco de 1 pista.
  - `RipNaming`: álbum, recopilación, varios discos, valores vacíos, caracteres no válidos, nombres reservados, rutas largas.
  - `SecureTrackRipper` con `IMmcTransport` simulado que sirve CD-DA sintético:
    - dos lecturas iguales → coinciden;
    - un bloque distinto en la lectura 2 que se resuelve en una relectura;
    - un bloque que nunca coincide → sospechosa;
    - errores C2 y sectores ilegibles → sospechosa;
    - desfase positivo, negativo y cero, incluido el relleno con ceros al principio y al final del disco;
    - límites de pista y CD-Extra.
  - `FfmpegEncoder`: codificar PCM sintético a FLAC y volver a decodificarlo con el decodificador existente da las mismas muestras; el MP3 se abre y dura lo esperado.
  - `MusicBrainzClient` con un `HttpMessageHandler` simulado: una, varias y ninguna coincidencia; 503 con reintento (y `Retry-After` limitado); tiempo agotado; `User-Agent`; límite de 1 petición por segundo; respuestas con nombres maliciosos (`..\`, caracteres de control).
  - `RipSession`: cancelación (borra el archivo a medias, conserva los terminados), archivos existentes, log.
  - ViewModel: cambio de modo, bloqueos, origen de los nombres, prioridad MusicBrainz sobre CD-Text, ediciones del usuario.
- **Con hardware** (usuario presente, GU90N): un CD prensado que esté en MusicBrainz, uno con CD-Text y uno quemado por la app (por la diferencia de TOC no estará en MusicBrainz y debe caer en CD-Text). Comparar el FLAC de una pista de un CD quemado por la app con el archivo fuente, teniendo en cuenta el desfase. Un disco rayado para ver una pista sospechosa. Medir el tiempo de un ripeo completo.

## 8. Decisiones tomadas

1. Uso: archivar CDs (usuario).
2. Formatos FLAC y MP3, carpetas `Artista\Álbum` (usuario).
   - Un formato por ripeo, con calidad seleccionable (usuario, tras leer el borrador).
   - Relleno automático con el CD-Text cuando MusicBrainz no da datos (usuario).
   - Logs en una carpeta junto a la app, no en la del ripeo (usuario).
3. Desfase corregido y doble lectura, sin internet (usuario, enfoque B).
4. MusicBrainz primero; si no hay datos, escritura manual (usuario).
5. Tercer modo Burn / Play / Rip (usuario, con mockup).
6. Flujo, nombres, relecturas y opciones de §5 (propuestas aceptadas por el usuario con el mockup).
7. Varios discos en subcarpetas `Disc N` (usuario).
8. `User-Agent` de MusicBrainz sin contacto por ahora (usuario).

Decisiones propias (el usuario las puede corregir al leer):
- Codificación con FFmpeg + LAME (§4, §6.3).
- Opciones de calidad: FLAC 0–8 (por defecto 4); MP3 CBR 128–320 kbps (por defecto 192) o VBR V0–V9.
- Disco entero, sin elegir pistas.
- Desfase guardado por modelo de unidad.
- Resolución de bloques con dos lecturas iguales; 3 relecturas como máximo.
- Búsqueda aproximada por TOC solo como sugerencias en el selector.
- IDs de MusicBrainz en las etiquetas.
- Recopilación decidida por el crédito "Various Artists" de MusicBrainz y una casilla editable.
- Carpeta `Rip logs` junto al `.exe`, con la alternativa en `%APPDATA%`.

## 9. Decisiones que quedan al builder

- Tamaño de bloque para comparar, cómo evitar la caché de la unidad y el tipo de suma, según medidas en la GU90N.
- Si la codificación se solapa con la lectura de la pista siguiente.
- Proyecto de `MusicBrainzClient` (`Core` o uno nuevo) y de `RipSession`.
- Cuándo se muestra la columna de artista de pista.
- Detalles del ETA y del formato exacto del log.

## 10. Cambios en el spec principal

- §2: quitar "Ripear CDs" de los no-objetivos; añadir a los objetivos una línea "**Ripeo de CD** (añadido después de v1)" que remita a este documento.
- §5 y §10: LAME y los codificadores de FFmpeg.
- §15: anotar que la búsqueda en MusicBrainz llegó con el ripeo; el envío sigue pendiente de diseño.
