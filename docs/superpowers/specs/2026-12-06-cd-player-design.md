# MusicBurner — Reproductor de CD: documento de diseño

Fecha: 2026-12-06 · Estado: borrador para aprobación · Complementa a `2026-12-04-musicburner-design.md` (el "spec principal").

## 1. Intención

Añadir un **reproductor de CD de audio** a MusicBurner. El usuario lo quiere para dos cosas:

1. **Escuchar los discos que quemó** y comprobar que suenan bien. Casi siempre es una escucha rápida y una comprobación de que **el inicio de cada pista no está cortado**. A veces escucha canciones enteras y el **paso de una pista a la siguiente o a la anterior**.
2. **Reproducir cualquier CD de audio insertado**, quemado o comercial.

Se eligió hacer el reproductor antes que el ripeo porque no plantea problemas de licencias. El ripeo sigue siendo un no-objetivo (§2 del spec principal) y se diseñará aparte.

## 2. Objetivos, no-objetivos y anti-objetivos

**Objetivos**
- Reproducir cualquier disco con al menos una pista de audio CD-DA: CD-R, CD-RW o prensado.
- Controles de transporte: anterior, retroceder, reproducir/pausa, detener, avanzar y siguiente. Búsqueda en la barra de progreso.
- Dos modos de comprobación:
  - **Intro scan**: los primeros N s de cada pista (10 s por defecto).
  - **Across changes**: N s antes y N s después de cada cambio de pista (5 s por defecto), pasando por la pausa entre pistas.
- Mostrar el CD-Text del disco cuando existe. Si no existe, "Pista N".
- Ofrecer "¿Escuchar ahora?" al terminar un quemado verificado.

**No-objetivos**
- Ripear CDs. Buscar metadatos en línea (MusicBrainz, §15 del spec principal).
- Reproducir archivos del proyecto: el reproductor solo lee el disco.
- Control de volumen, ecualizador o cualquier proceso del audio. El volumen lo pone Windows.
- Corrección del desfase de lectura de la unidad. Ver §6.2.
- Reproducción analógica con PLAY AUDIO (la unidad de referencia, USB, no tiene salida analógica).
- Pistas ocultas en el pregap de la pista 1 (HTOA), CD+G, de-énfasis de discos con pre-énfasis.
- Reproducir y quemar a la vez, o usar más de una unidad a la vez.

**Anti-objetivos**
- **Cortes o chasquidos causados por la app** y no por el disco. Engañarían justo la comprobación para la que existe el reproductor. Un fallo de la app (buffer vacío) y un error de lectura del disco se muestran distinto (§6.5).
- Que el reproductor interfiera con un quemado, un borrado o una verificación.
- Que el modo Play esconda o altere el proyecto abierto.
- Añadir ejecutables externos, instalación o una dependencia con problemas de licencia.

## 3. Restricciones

Las del spec principal (§3), en particular:
- Un único `.exe` portable, sin permisos de administrador.
- Todo acceso a la unidad pasa por `IMmcTransport` (IMAPI2 `IDiscRecorder2Ex` en Windows).
- Solo `Platform.*` usa APIs del sistema operativo. El código compartido se compila y prueba también en Linux (§5.3 del spec principal).
- Una sola unidad física: las pruebas con hardware necesitan al usuario presente.
- Hallazgo de hardware relevante (§14): READ TOC formato 5 (CD-Text) tarda ~8 s en la GU90N.

## 4. Enfoques considerados

**Dónde vive el reproductor** (elegido por el usuario con mockups):

| Enfoque | Resultado |
|---|---|
| **A. Modos Burn / Play en la misma ventana.** El LCD, la tabla y la barra de acciones cambian de contenido según el modo. | **Elegido.** Una sola ventana, mismo estilo, reutiliza el LCD. Con una sola unidad no se puede quemar mientras se reproduce. |
| B. Franja de transporte dentro de la pantalla de quemado | Descartado: dos listas de pistas a la vista (disco y proyecto) que se confunden. |
| C. Ventana de reproductor aparte | Descartado: dos ventanas que coordinar y bloqueo de REC mientras el reproductor usa la unidad. |

**Cómo se lee el audio**: una sola opción razonable. READ CD digital (como la verificación) y salida por la tarjeta de sonido del PC. PLAY AUDIO analógico no sirve: la GU90N y casi todas las unidades actuales no tienen salida analógica conectada.

**Salida de audio** (elegida por el usuario):

| Enfoque | Resultado |
|---|---|
| **miniaudio** (C, dominio público / MIT-0), compilado como DLL con el mismo esquema que FFmpeg | **Elegido.** Sigue solo al dispositivo de salida por defecto de Windows, convierte 44,1 kHz a la frecuencia del dispositivo, y el port a Linux recibe la salida de audio sin código nuevo. Coste: otra compilación nativa (~300 KB). |
| WASAPI con interop COM propio | Descartado: hay que escribir a mano la gestión de cambios de dispositivo, y Linux necesitaría su propia salida. |
| NAudio (NuGet) | Descartado: solo Windows; añade una biblioteca solo para llamar a WASAPI. |

## 5. Interfaz (modo Play)

### 5.1 Estructura

```
┌ LCD ─────────────────────────────────────────────┐
│ PLAY · TRACK 03   01:24 / 03:41   ▶   DISC 41:07 │
│ Intérprete — Título de la pista       CD-Text ✓  │
│ ▕██████████░░░░░░░░░░░░░░░░▏  (barra = pista)    │
└──────────────────────────────────────────────────┘
 [Burn] [Play]
 #   Título          Intérprete   Inicio   Duración
 3 ▶ Título 3        Intérprete   08:11    03:41     ← doble clic reproduce
 ⏮ ◀◀ ▶/❚❚ ■ ▶▶ ⏭          [Intro scan] [Across changes] [Expulsar]
 Opciones · Proyecto                    GU90N · CD de audio, 12 pistas
```

- **Selector Burn / Play** encima de la tabla. Se bloquea mientras se quema, borra o verifica.
- **LCD en Play**: número de pista, tiempo de la pista `transcurrido / duración`, estado (▶, ❚❚, ■, `INTRO`, `ACROSS`), duración total del disco, título e intérprete de la pista (o del álbum, si la pista no tiene), indicador de CD-Text, y una barra de progreso de la pista que se puede pulsar o arrastrar.
- **Tabla en Play**: solo lectura. Columnas #, título, intérprete, inicio y duración. La pista que suena se resalta. Las pistas de datos aparecen atenuadas, con el texto "Datos", y no se reproducen.
- **Barra de acciones en Play**: transporte, Intro scan, Across changes y Expulsar. REC, Añadir y Extra no aparecen.
- Pie de ventana sin cambios. "Proyecto" sigue disponible y actúa sobre el proyecto de Burn.
- Todos los textos nuevos, en español e inglés.

### 5.2 Comportamiento

- **Inicio de pista**: en el índice 1 de la pista, como un reproductor de CD. Es lo que permite oír un inicio cortado.
- **Tiempo en la pausa** (decisión propia): la app no detecta el índice 0. READ TOC formato 0 solo da el índice 1, y leer el subcanal Q no está probado en la GU90N. La pausa cuenta como el final de la pista anterior: tiempo positivo, sin tiempo negativo. En la tabla, "Inicio" es el índice 1 y "Duración" va de un índice 1 al siguiente (incluye la pausa que sigue), como en un reproductor de mesa sin subcanal.
- **Anterior**: si han pasado más de 3 s de la pista, vuelve a su inicio; si no, va a la pista anterior.
- **Siguiente / anterior** dentro de Intro scan o Across changes: saltan al siguiente o anterior tramo del escaneo.
- **Retroceder / avanzar**: saltos de 5 s.
- **Detener**: para la reproducción y vuelve al inicio de la pista seleccionada.
- **Fin del disco**: se detiene en el lead-out y selecciona la pista 1.
- **Intro scan**: para cada pista de audio, desde el índice 1 durante N s (Opciones, 10 por defecto).
- **Across changes**: para cada cambio de pista *i → i+1*, desde N s antes del índice 1 de *i+1* hasta N s después (Opciones, 5 por defecto). El tramo incluye el final de *i*, la pausa y el inicio de *i+1*. Con la primera pista seleccionada empieza en el primer cambio; si no, en el cambio que entra a la pista seleccionada.
- **Unión entre tramos** de Intro scan y Across changes (usuario): **salto directo**, sin silencio ni fundido, como el escaneo de un reproductor de mesa. El lector precarga el tramo siguiente antes de que termine el actual, para que la app no añada ninguna pausa propia en la unión.
- **Doble clic** en una fila: reproduce esa pista.
- **Atajos** (decisión propia): Espacio reproduce/pausa; Ctrl+← y Ctrl+→ pasan a la pista anterior/siguiente. Solo en modo Play.

### 5.3 Cambio de modo y disco

- La app arranca siempre en modo Burn.
- **Disco insertado en modo Burn**:
  - si el disco tiene audio (`MediaInfo.ClosedAudio`) y el proyecto está vacío, la app pasa a Play;
  - si hay un proyecto cargado, el LCD solo avisa "CD de audio · pulsa Play" y no cambia de modo.
- **Pasar de Play a Burn** detiene la reproducción.
- **Disco no válido en Play** (vacío, de datos, MP3-CD, sin disco): el LCD muestra `NO ES CD DE AUDIO` o `NO DISC` y los controles quedan desactivados. Un disco mixto (CD-Extra) reproduce solo sus pistas de audio.
- **Expulsar** detiene y expulsa. Si el disco se saca con el botón físico de la unidad, la lectura falla con "not ready": se detiene sin diálogo de error y el LCD pasa a `NO DISC`.
- **Al terminar un quemado**: si la verificación termina bien (o no había verificación) y "Expulsar al terminar" está **desactivado**, la app pregunta "¿Escuchar ahora?". "Sí" cambia a Play y empieza en la pista 1. Si "Expulsar al terminar" está activado (por defecto), se expulsa como hoy y no se pregunta. Con varias copias, se pregunta solo tras la última.

### 5.4 Opciones

Nueva sección **Reproductor**, guardada en el `.json` portable:
- duración de Intro scan: 10 s por defecto, de 3 a 30;
- duración de Across changes (a cada lado del cambio): 5 s por defecto, de 2 a 15.

## 6. Diseño técnico

### 6.1 Componentes

| Pieza | Proyecto | Qué hace |
|---|---|---|
| `CdAudioReader` | `Optical` | Lectura en streaming de sectores CD-DA con READ CD, reintentos y tiempo máximo de bloqueo. Se **extrae** del `AudioReader` privado de `DiscVerifier`, que pasa a usarlo. La verificación no cambia de comportamiento: sus pruebas siguen pasando sin tocarlas. |
| `DiscToc` / lector de disco | `Optical` | READ TOC formato 0 (pistas, índice 1, tipo audio/datos, lead-out) y CD-Text. El CD-Text reutiliza la lectura con reintentos y fusión de la verificación (`CdTextPackMerger`, `CdTextEncoder.Decode`). |
| `PlaybackPlan` | `Core` u `Optical` (código puro) | Convierte el TOC y el modo (normal, Intro scan, Across changes) en una lista de tramos `[LBA inicio, LBA fin)`. Siguiente/anterior/fin de tramo se resuelven aquí. Se prueba sin hardware. |
| `CdPlayer` | `Optical` (motor) | Máquina de estados (detenido, reproduciendo, en pausa, buscando). Un hilo lector llena un buffer circular desde `CdAudioReader`; la salida de audio lo vacía. Publica la posición y los eventos. |
| `IAudioOutput` + `MiniaudioOutput` | `Audio` | Salida PCM 44 100 Hz, 16 bits, estéreo, intercalado, hacia el dispositivo por defecto. Iniciar, pausar, detener, vaciar, y una devolución de llamada que pide muestras. |
| `PlayerViewModel` y cambios de vista | `App` | Modo Play, LCD, tabla, barra de acciones, "¿Escuchar ahora?", opciones. |

`IAudioOutput` está en un proyecto compartido porque miniaudio funciona en Windows y Linux. La parte de plataforma es solo la DLL nativa de cada sistema, igual que FFmpeg.

### 6.2 Lectura del disco

- READ CD (BEh), tipo de sector CD-DA, 2352 bytes de datos de usuario, sin C2, en bloques que respeten `IMmcTransport.MaxTransferBytes`.
- **Hilo**: el reproductor abre su propio `IMmcTransport`. En Windows, cada `ImapiTransport` crea su propio hilo de trabajo MTA (`DriveWorker`), así que la lectura no corre en el hilo de la UI. `DriveMonitor` abre un transporte nuevo en cada sondeo (`DriveMediaSource`); por eso hace falta la coordinación de §6.3.
- **Lectura adelantada**: ~3 s de buffer circular (decisión del builder si las medidas piden otra cifra). Una búsqueda vacía el buffer y relee desde el nuevo LBA.
- **Velocidad**: al empezar se pide una velocidad baja de lectura (SET CD SPEED, objetivo ~4x) para que la unidad haga menos ruido. Si la unidad rechaza el comando, se sigue sin error. Al salir de Play se restaura la velocidad máxima, como hace la verificación antes de leer.
- **Sin acceso exclusivo**: leer no lo necesita. Quemar, borrar y verificar siguen tomándolo como hoy.
- **Desfase de lectura**: no se corrige. La verificación lo calcula comparando contra la imagen quemada; un CD comercial no tiene con qué comparar. En la GU90N son 132 muestras (~3 ms): no se oye, y un inicio cortado se juzga igual de bien.
- **Error de lectura** tras los reintentos de `CdAudioReader`: se reproduce silencio en esos sectores, el LCD muestra `ERR LECTURA` unos segundos y se registra en el log `--diag`. La reproducción continúa.

### 6.3 Coordinación con `DriveMonitor`

`DriveMonitor` sondea cada 2 s (TEST UNIT READY + GET EVENT STATUS NOTIFICATION). Cuando detecta un cambio, lee el medio completo, lo que incluye MODE SELECT.
- Mientras el reproductor tiene la unidad, el sondeo no debe lanzar la lectura completa del medio ni enviar comandos entre lecturas de audio que cambien el estado de la unidad.
- El builder elige cómo: suspender el monitor (`SuspendAsync`, como en el quemado) y detectar la expulsión por el error de lectura, o serializar el sondeo ligero con las lecturas en el mismo hilo de unidad.
- En pausa o detenido, el monitor vuelve a funcionar normalmente, para detectar un cambio de disco.

### 6.4 Salida de audio (miniaudio)

- **Shim nativo en C** (`native/miniaudio/`): una capa fina sobre `ma_device` que exporta funciones simples (abrir con una devolución de llamada, iniciar, detener, cerrar, último error). Se evita mapear en P/Invoke las estructuras de configuración de miniaudio, que cambian entre versiones.
- Script de compilación reproducible `native/miniaudio/build-win-x64.sh` con la misma cadena mingw que FFmpeg. Versión de miniaudio fijada. El script queda escrito para añadir linux-x64 después.
- La DLL va incrustada en el single-file y se carga como FFmpeg (`NATIVE_DLL_SEARCH_DIRECTORIES` o resolver). **Se prueba en una máquina Windows limpia.**
- Modo compartido, dispositivo por defecto. Si el usuario cambia el dispositivo por defecto o conecta auriculares, el sonido lo sigue (enrutado automático de miniaudio). Si se queda sin dispositivo, la reproducción se pausa y el LCD avisa `SIN SALIDA DE AUDIO`.
- La devolución de llamada de audio nunca bloquea ni reserva memoria: solo copia del buffer circular (un productor, un consumidor). Si el buffer está vacío, entrega silencio y cuenta un **subdesbordamiento** (§6.5).
- Sin volumen propio: las muestras salen sin modificar.

### 6.5 Distinguir fallos de la app y del disco

Para no engañar a la comprobación (decisiones propias):
- **Error de lectura del disco**: `ERR LECTURA` en el LCD (§6.2).
- **Lectura lenta**: un disco rayado o marginal a menudo no falla. La unidad reintenta por dentro, baja de velocidad y vuelve a buscar, y una lectura puede tardar más que el buffer. Eso es un **problema del disco**. Si el buffer se vacía mientras el hilo lector está esperando una lectura en curso:
  - la salida **se pausa** (no se rellena con silencio), espera a tener ~1 s de buffer y sigue;
  - el LCD muestra `LECTURA LENTA` y se registra en `--diag` con la posición y el tiempo de la lectura.
  - Así la pausa audible queda marcada como del disco, y nunca se confunde con un corte grabado en el disco.
- **Subdesbordamiento de la app**: el buffer se vacía sin ninguna lectura en curso que lo explique (por ejemplo, el hilo lector no llegó a tiempo). Se trata igual (pausa y rellenado), pero el LCD muestra `BUF` y el log lo marca como fallo de la app que hay que investigar.

### 6.6 Licencias

- miniaudio: dominio público o MIT-0, a elección. Se añade a `THIRD-PARTY-NOTICES.md` y a §10 del spec principal.
- No hay codificadores ni otros componentes nuevos.

## 7. Pruebas

- **Sin hardware** (como el resto del motor, §5.3 regla 4):
  - `PlaybackPlan`: tramos de Intro scan y Across changes, siguiente/anterior, discos mixtos, pistas cortas (más cortas que N s).
  - `CdPlayer` con `IMmcTransport` simulado que sirve CD-DA sintético e `IAudioOutput` simulado: posición, búsqueda, pausa, fin de disco, error de lectura (silencio + evento), expulsión ("not ready").
  - Buffer circular: un productor y un consumidor, subdesbordamiento; distinción entre `LECTURA LENTA` (lectura en curso lenta, con transporte simulado que tarda) y `BUF`.
  - `DiscVerifier`: las pruebas existentes pasan sin cambios tras extraer `CdAudioReader`.
  - ViewModel: cambio de modo, bloqueo durante el quemado, cambio automático a Play con proyecto vacío, "¿Escuchar ahora?" según "Expulsar al terminar".
- **Con hardware** (usuario presente): un CD quemado por la app y un CD comercial con y sin CD-Text en la GU90N; Intro scan y Across changes completos; cambiar de auriculares a altavoces durante la reproducción; sacar el disco con el botón físico.

## 8. Decisiones tomadas

1. Modos Burn / Play en la misma ventana (usuario, con mockups).
2. Lectura digital con READ CD (propuesta aceptada por el usuario).
3. Salida con miniaudio (usuario).
4. Sin corrección de desfase de lectura (propuesta aceptada).
5. Comportamiento de §5.2 y §5.3, incluido Intro scan 10 s y Across changes 5 s ajustables (propuestas aceptadas por el usuario).
6. Salto directo entre tramos de los escaneos, sin silencio ni fundido (usuario).

Decisiones propias, tomadas tras la revisión del builder (el usuario puede corregirlas al leer):
- Sin detección del índice 0 ni tiempo negativo en la pausa (§5.2).
- Lectura lenta: pausa y rellenado del buffer con `LECTURA LENTA`, distinto de `BUF` (§6.5).
- Atajos de teclado y rangos de las opciones del reproductor (§5.2, §5.4).

## 9. Decisiones que quedan al builder

- Tamaño del buffer y de cada READ CD, y la velocidad de lectura exacta, según medidas en la GU90N.
- Coordinación concreta con `DriveMonitor` (§6.3).
- Dónde vive `PlaybackPlan` (`Core` u `Optical`).
- La API exacta del shim de miniaudio.
- Cómo se muestra el CD-Text que llega tarde (~8 s en la GU90N): la tabla aparece con "Pista N" y los títulos se rellenan al llegar. Se puede reproducir antes de que llegue.
