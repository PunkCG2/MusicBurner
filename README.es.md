# MusicBurner

[English](README.md) · **Español**

Una aplicación portable para Windows dedicada a los **CDs de audio**: quemarlos con CD-Text, reproducirlos y ripearlos
a FLAC o MP3.

- **Quemar** CDs de audio Red Book en Disc-At-Once a partir de archivos MP3, FLAC, WAV y WMA, con CD-Text que los
  estéreos de auto y los equipos hi-fi pueden mostrar. Al terminar, el disco se verifica bit a bit.
- **Reproducir** cualquier CD de audio (quemado o prensado) por la salida de sonido del PC, con los modos Intro scan y
  Across changes para comprobar el inicio de las pistas y los cambios entre ellas.
- **Ripear** CDs de audio a FLAC o MP3 con corrección del desfase de lectura y dos lecturas por pista, nombres desde
  MusicBrainz o desde el CD-Text del disco, y carátula del Cover Art Archive.

Un único `MusicBurner.exe` autocontenido, sin instalador ni permisos de administrador, con interfaz en español e
inglés.

> Para todo lo demás (cómo funciona cada modo, opciones, formatos de archivo, arquitectura, compilación de las
> bibliotecas nativas, pruebas y hallazgos con hardware real), consulta la **[guía completa](docs/GUIDE.md)** (en
> inglés). Los documentos de diseño en español están en [`docs/superpowers/specs/`](docs/superpowers/specs).

## Requisitos

- Windows 10 u 11, x64.
- Una grabadora de CD/DVD (interna o USB). Para el CD-Text, la unidad debe admitir SAO y subcanal R-W.
- Discos CD-R o CD-RW. La capacidad real, incluidos los Mini CD, se lee del ATIP del disco.

## Descarga y uso

1. Descarga `MusicBurner.exe` de una versión publicada o compílalo (ver abajo).
2. Colócalo en cualquier carpeta en la que puedas escribir y ejecútalo. La configuración se guarda en
   `MusicBurner.settings.json` junto al exe (o en `%APPDATA%\MusicBurner` si esa carpeta es de solo lectura).
3. SmartScreen de Windows avisa en el primer arranque porque el exe aún no está firmado (ver
   [firma de código](docs/CODE_SIGNING_POLICY.md), en inglés).

Línea de comandos:

```
MusicBurner [--demo] [--diag]
  --demo   Usa una grabadora simulada (no se escribe ningún disco).
  --diag   Escribe un registro de diagnóstico en %LOCALAPPDATA%\MusicBurner\logs (también MUSICBURNER_DIAG=1).
```

## Compilar desde el código

Requiere el [SDK de .NET 10](https://dotnet.microsoft.com/download) y PowerShell 7.

```powershell
dotnet build MusicBurner.sln -c Release
dotnet test MusicBurner.sln -c Release
pwsh scripts/publish-win.ps1   # genera out/win-x64/MusicBurner.exe
```

Las DLL de FFmpeg (LGPL) y miniaudio están precompiladas e incluidas en el repositorio; sus scripts de compilación
reproducibles están en [`native/`](native). La guía tiene los detalles.

## Estado

Versión 1.0.0, solo Windows. Probada con hardware real, una unidad USB HL-DT-ST GU90N. Está previsto un port a Linux
con la misma interfaz; los proyectos compartidos ya compilan y pasan sus pruebas en Linux en la CI.

## Firma de código

Cuando la SignPath Foundation acepte el proyecto, las versiones publicadas irán firmadas: firma de código gratuita
de [SignPath.io](https://about.signpath.io/), certificado de [SignPath Foundation](https://signpath.org/). Ver la
[política de firma de código](docs/CODE_SIGNING_POLICY.md) (en inglés), con los roles del equipo y la declaración
de privacidad.

## Licencia

MusicBurner es software libre bajo la **Licencia Pública General de GNU, versión 3 o posterior** ([LICENSE](LICENSE)).
Incluye componentes de terceros con sus propias licencias (FFmpeg y LAME bajo LGPL, TagLib# bajo LGPL, Avalonia y
otros bajo MIT, fuentes bajo OFL); consulta [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
