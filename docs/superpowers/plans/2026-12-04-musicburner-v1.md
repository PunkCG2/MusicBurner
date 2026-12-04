# MusicBurner v1 (Windows) — Plan de implementación

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Construir la versión 1 de MusicBurner para Windows. Es un único `.exe` portable que quema CDs de audio en modo SAO con CD-Text a partir de MP3, FLAC, WAV y WMA, verifica el disco al terminar y tiene la interfaz "Hi-fi retro".

**Architecture:**
- Proyectos .NET 10 separados por responsabilidad:
  - `Core`: modelo, layout y CD-Text.
  - `Optical`: motor MMC compartido.
  - `Audio`: FFmpeg.
  - `Tags`: TagLib#.
  - `Platform.Windows`: transporte IMAPI2.
  - `App`: Avalonia.
- Todo lo que no está en `Platform.*` es portable a Linux.
- El motor MMC habla con la unidad solo a través de `IMmcTransport`. En v1 lo implementa `IDiscRecorder2Ex` de IMAPI2.

**Tech Stack:**
- .NET 10 SDK 10.0.404 (instalado) y C#.
- Avalonia (última estable, fijada) con CommunityToolkit.Mvvm.
- TagLibSharp.
- FFmpeg.AutoGen más una compilación mínima LGPL de FFmpeg.
- IMAPI2 por COM.
- Pruebas con xUnit y FluentAssertions.

**Spec:** `docs/superpowers/specs/2026-12-04-musicburner-design.md` (en adelante, "el diseño"). Cada tarea cita las secciones que implementa, y quien la ejecute debe leerlas.

## Global Constraints

- **Plataforma y publicación**
  - TFM `net10.0` en los proyectos compartidos y `net10.0-windows` solo en `Platform.Windows` y `App`.
  - Publicación: `win-x64`, self-contained, `PublishSingleFile=true`, `IncludeNativeLibrariesForSelfExtract=true`. **Sin Native AOT.**
  - Analizador `CA1416` como error en todos los proyectos. El código de Windows lleva `[SupportedOSPlatform("windows")]`.
  - Los proyectos compartidos (`Core`, `Optical`, `Audio`, `Tags` y sus tests) deben compilar y pasar sus pruebas en Linux (WSL Ubuntu 26.04).
  - Versiones de paquetes fijadas en `Directory.Packages.props` (Central Package Management).
- **Permisos y configuración**
  - Sin permisos de administrador.
  - Configuración en `MusicBurner.settings.json` junto al `.exe`. Si esa carpeta no se puede escribir, se usa `Environment.SpecialFolder.ApplicationData/MusicBurner/`.
- **Formato de audio**
  - 2352 bytes/sector = 588 frames estéreo de 16 bit a 44 100 Hz.
  - 75 sectores/s.
  - Pregap de la pista 1: 150 sectores.
  - Silencio inicial por defecto: 3 s (225 sectores), configurable entre 0 y 10 s.
  - Pausa entre pistas por defecto: 0 s.
  - Máximo 99 pistas. Mínimo 4 s (300 sectores) por pista.
- **CD-Text**
  - Packs de 18 bytes con CRC-16 CCITT (x^16+x^12+x^5+1, valor inicial 0, resultado invertido, MSB primero).
  - Como máximo 253 packs de texto más 3 SIZE_INFO por bloque.
  - Idioma por defecto 0x0A (español). Juego de caracteres ISO-8859-1, o "solo ASCII".
  - En el lead-in no se aplica Reed-Solomon ni intercalado.
- **Unidad de referencia**: HL-DT-ST GU90N por USB. `MaxTransferBytes` ≤ 65 536.
- **Licencias**: la app es GPL-3.0-or-later. FFmpeg se compila LGPL, sin `--enable-gpl` ni nonfree.
- **Interfaz**
  - Textos de la UI en `.resx`, en español e inglés, sin literales en las vistas.
  - Tema oscuro por defecto.
  - Color del LCD por defecto `#FF3B2F`, color de acento por defecto `#D4281C`.
- **Hardware**: solo una tarea a la vez toca la unidad física. Los pasos marcados **[HW]** necesitan al usuario presente.

## Review Focus

1. **Proyecto con archivos movidos o borrados**: al abrir, la fila queda marcada, REC se bloquea y no hay excepción. Lo cubre la Task 12, test `Load_MissingFile_MarksTrackMissing`.
2. **Disco cambiado o retirado durante la edición o justo antes de REC**: el LCD vuelve a `NO DISC` o a la nueva capacidad, y REC se revalida en el momento de pulsarlo. Lo cubre la Task 17, test `Rec_RevalidatesMediaAtPress`.
3. **Cancelar o perder la unidad USB en medio del quemado**: el error se muestra como mensaje claro, sin colgarse, y la imagen temporal se borra. Lo cubre la Task 5, test `Burn_TransportThrowsMidWrite_ReleasesExclusiveAndRethrowsBurnException`, y la Task 17, test `Burn_Failure_DeletesTempImage`.
4. **Archivo corrupto, WMA con DRM o formato no soportado**: se rechaza al importar con un aviso, sin abortar el resto de la importación. Lo cubre la Task 9, test `Open_DrmWma_ThrowsUnsupportedAudioException`, y la Task 15, test `Import_MixedValidAndInvalid_AddsValidReportsInvalid`.
5. **Poco espacio en la carpeta temporal para la imagen de unos 800 MB**: aviso antes de empezar, sin escribir nada al disco. Lo cubre la Task 17, test `Burn_InsufficientTempSpace_BlocksBeforeWriting`.

---

## Fases y paralelismo

| Fase | Tareas | Modo |
|---|---|---|
| 0. Base | T0, T1 | Secuencial (agente principal) |
| 1. Flujos | Flujo A: T2 → T3 · Flujo B: T4 → T5 · Flujo C: T6 → T7 · Flujo D: T8 → T9 → T10 · Flujo E: T11 → T12 · Flujo F: T13 → T14 → T15 → T16 | **6 flujos en paralelo** (subagentes Opus), cada uno en su propio worktree |
| 2. Spike HW | T18 **[HW]** (requiere T2, T3, T5 y T6 integrados) | Secuencial |
| 3. Integración | T17, T19, T20 **[HW]** | Secuencial |
| Condicional | TF (respaldo `IRawCDImageCreator`) solo si falla T18 | — |

- Cada flujo trabaja solo dentro de su proyecto o carpeta, indicado en **Files**. Los contratos de T1 no se modifican en los flujos.
- Si un flujo necesita cambiar un contrato, se detiene y lo reporta al agente principal.

---

### Task 0: Repositorio, solución y CI

**Files:**
- Create:
  - `.gitignore` (estándar de .NET, más `.superpowers/`, `*.mbimg`, `native/ffmpeg/out/`)
  - `LICENSE` (texto GPL-3.0)
  - `Directory.Build.props`
  - `Directory.Packages.props`
  - `MusicBurner.sln`
  - `src/MusicBurner.{Core,Optical,Audio,Tags}/*.csproj` (`net10.0`)
  - `src/MusicBurner.Platform.Windows/*.csproj` y `src/MusicBurner.App/*.csproj` (`net10.0-windows`)
  - `tests/MusicBurner.{Core,Optical,Audio,Tags,Platform.Windows,App}.Tests/*.csproj`
  - `.github/workflows/ci.yml`
  - `scripts/test-linux.sh`

- [ ] **Step 1:** `git init` y primer commit con el diseño y este plan (`docs/`).
- [ ] **Step 2:** Configurar `Directory.Build.props`:
  - `Nullable=enable`, `TreatWarningsAsErrors=true`, `AnalysisLevel=latest`, `<WarningsAsErrors>CA1416</WarningsAsErrors>`, `LangVersion=latest`.
  - `Directory.Packages.props` fija: Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent, CommunityToolkit.Mvvm, TagLibSharp, FFmpeg.AutoGen, xunit, xunit.runner.visualstudio, FluentAssertions, Microsoft.NET.Test.Sdk y Microsoft.Extensions.DependencyInjection. Usar las últimas estables a la fecha y anotarlas en el commit.
- [ ] **Step 3:** Referencias entre proyectos:
  - Optical → Core
  - Audio → Core
  - Tags → Core
  - Platform.Windows → Optical
  - App → todos
  - Cada test → su proyecto
- [ ] **Step 4:** `ci.yml` con dos jobs:
  - `windows-latest`: `dotnet build` + `dotnet test`.
  - `ubuntu-latest`: `dotnet test tests/MusicBurner.Core.Tests tests/MusicBurner.Optical.Tests tests/MusicBurner.Audio.Tests tests/MusicBurner.Tags.Tests`.
  - `scripts/test-linux.sh` ejecuta lo mismo en WSL.
- [ ] **Step 5:** Instalar el .NET 10 SDK en WSL (Ubuntu 26.04), con `apt install dotnet-sdk-10.0` o con `dotnet-install.sh`.
- [ ] **Step 6:** Verificar.
  - Run: `dotnet build` (Windows). Expected: sin errores.
  - Run: `wsl -d Ubuntu-26.04 -- bash scripts/test-linux.sh`. Expected: `Passed!` en los 4 proyectos (aún vacíos).
- [ ] **Step 7:** Commit `chore: scaffold solution, CPM, CI`.

---

### Task 1: Contratos — modelo, DiscLayout e interfaces de plataforma

Implementa del diseño: §5.1, §6.3 (herencia), §9.2 y §11.3 (modelo).

**Files:**
- Create in `src/MusicBurner.Core/`:
  - `Model/CdTextField.cs`
  - `Model/InheritableValue.cs`
  - `Model/DiscMetadata.cs`
  - `Model/TrackItem.cs`
  - `Model/BurnProject.cs`
  - `Layout/DiscLayout.cs`
  - `Layout/DiscLayoutBuilder.cs`
  - `Layout/LayoutValidation.cs`
  - `Audio/IPcmImage.cs`
  - `CdText/CdTextBlock.cs` (solo record contenedor)
- Create in `src/MusicBurner.Optical/`:
  - `IMmcTransport.cs`
  - `MmcResult.cs`
  - `IDriveWatcher.cs`
  - `IDiscBurner.cs`
  - `IMediaInfoProvider.cs`
  - `IDiscEraser.cs`
  - `IDiscVerifier.cs`
  - `BurnOptions.cs`
  - `BurnProgress.cs`
  - `MediaInfo.cs`
  - `VerifyReport.cs`
  - `OpticalException.cs`
- Test: `tests/MusicBurner.Core.Tests/Layout/DiscLayoutBuilderTests.cs`, `Model/InheritanceTests.cs`

**Interfaces:**
- Produces (todas las tareas posteriores lo usan tal cual):

```csharp
// Core
public enum CdTextField { Title, Performer, Songwriter, Composer, Arranger, Message, Genre, Isrc /*track*/, UpcEan /*disc*/ }
public sealed class TrackItem {
  public required string SourcePath { get; set; }
  public long SourceFrames { get; set; }                 // frames 44.1k tras decodificar/remuestrear
  public IDictionary<CdTextField,string?> Own { get; }   // null/ausente = hereda
  public IDictionary<string,string?> Extra { get; }      // año, comentario, sello, carátula(ruta)
  public int PauseBeforeSectors { get; set; }            // pregap index0 (0 por defecto; ignorado en pista 1)
  public bool IsMissing { get; set; }
}
public sealed class DiscMetadata { public IDictionary<CdTextField,string?> Values { get; } }
public sealed class BurnProject {
  public DiscMetadata Disc { get; }; public IList<TrackItem> Tracks { get; }
  public int InitialSilenceSectors { get; set; } = 225; public int DitherSeed { get; set; }
  public string? Effective(TrackItem t, CdTextField f);   // Own ?? Disc ?? null
}
public sealed record TrackLayout(int Number, long Index0Lba, long Index1Lba, long EndLba /*exclusivo*/,
                                 long AudioFrameOffset /*en la imagen PCM*/, string? Isrc);
public sealed record DiscLayout(IReadOnlyList<TrackLayout> Tracks, long LeadOutLba, string? Mcn) {
  public long TotalSectors => LeadOutLba; }               // LBA 0 = index 1 de la pista 1 (convención del Step 3)
public static class DiscLayoutBuilder { public static DiscLayout Build(BurnProject p); }
public static class LayoutValidation { public static IReadOnlyList<LayoutIssue> Validate(DiscLayout l, long capacitySectors); }
public sealed record LayoutIssue(LayoutIssueKind Kind, int? Track);
public enum LayoutIssueKind { TooManyTracks, TrackTooShort, OverCapacity }
public interface IPcmImage { long TotalFrames { get; } int Read(long frameOffset, Span<byte> dest); } // 4 bytes/frame LE
public sealed record CdTextBlock(byte LanguageCode, ReadOnlyMemory<byte> Packs /*18·n bytes*/);

// Optical
public readonly record struct MmcSense(byte Key, byte Asc, byte Ascq);
public sealed record MmcResult(bool Ok, MmcSense Sense, int BytesTransferred);
public interface IMmcTransport : IDisposable {
  int MaxTransferBytes { get; }
  void AcquireExclusive(string appName); void ReleaseExclusive();
  MmcResult Execute(ReadOnlySpan<byte> cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut, TimeSpan timeout);
}
public sealed record DriveId(string Id, string DisplayName);
public interface IDriveWatcher { IReadOnlyList<DriveId> Drives { get; } event EventHandler? DrivesChanged; IMmcTransport Open(DriveId id); }
public enum MediaKind { None, CdR, CdRw, Other }
public enum MediaState { None, Blank, Appendable, Closed }
public sealed record MediaInfo(MediaKind Kind, MediaState State, long LeadInStartLba, long LastLeadOutLba,
                               IReadOnlyList<int> WriteSpeedsX, bool CdTextCapable, bool TestWriteCapable, bool BufeCapable);
public interface IMediaInfoProvider { MediaInfo Query(IMmcTransport t); }
public interface IDiscEraser { void QuickErase(IMmcTransport t, CancellationToken ct); }
public sealed record BurnOptions(int SpeedX, bool TestWrite, bool Bufe);
public sealed record BurnProgress(BurnPhase Phase, double Fraction);
public enum BurnPhase { Preparing, LeadIn, Program, Finalizing, Verifying, Done }
public interface IDiscBurner { void Burn(IMmcTransport t, DiscLayout layout, IPcmImage image, CdTextBlock? cdText,
                                         BurnOptions o, IProgress<BurnProgress> p, CancellationToken ct); }
public interface IDiscVerifier { VerifyReport Verify(IMmcTransport t, DiscLayout layout, IPcmImage image,
                                                     CdTextBlock? cdText, IProgress<BurnProgress> p, CancellationToken ct); }
public sealed record TrackVerify(int Number, bool Ok, int DifferingSectors, int C2Errors, uint Crc32);
public enum CdTextVerify { Ok, Mismatch, NotVerifiable, Absent }
public sealed record VerifyReport(bool TocOk, CdTextVerify CdText, IReadOnlyList<TrackVerify> Tracks, int ReadOffsetSamples) {
  public bool Ok => TocOk && CdText is not CdTextVerify.Mismatch && Tracks.All(t => t.Ok); }
public class OpticalException(string message, MmcSense? sense = null) : Exception(message) { public MmcSense? Sense { get; } = sense; }
```

- [ ] **Step 1: Escribir las pruebas que fallan** (`DiscLayoutBuilderTests`):
  - `Build_ThreeTracksNoPauses_Track1Index0AtMinus150`
    - Pistas de 441 000, 882 000 y 300 · 588 frames. Silencio inicial de 225 sectores.
    - Pista 1: `Index0Lba = -150`, `Index1Lba = 0`, `EndLba = 225 + 750 = 975`. 441 000 / 588 = 750 sectores exactos.
    - Pista 2: `Index0Lba = Index1Lba = 975`.
    - `LeadOutLba = 975 + 1500 + 300 = 2775`.
  - `Build_TrackNotSectorAligned_PadsOnlyWithPause`
    - Pista 1 de 1000 frames y pista 2 con `PauseBeforeSectors = 150`. La pista 1 se rellena hasta el sector (2 sectores).
    - Sin pausa, la frontera se redondea al sector más cercano: 1000 frames → 2 sectores (1176), porque 1000/588 = 1,70.
  - `Build_InitialSilenceZero_Index1StartsAt0_NoExtraSectors`.
  - `Validate_100Tracks_ReturnsTooManyTracks`, `Validate_TrackUnder300Sectors_ReturnsTrackTooShort`, `Validate_LeadOutBeyondCapacity_ReturnsOverCapacity` (capacidad 359 843).
  - `InheritanceTests`:
    - `Effective_OwnNull_ReturnsDiscValue`
    - `Effective_OwnSet_ReturnsOwn`
    - `ClearOwn_RevertsToInherited`
- [ ] **Step 2:** Run: `dotnet test tests/MusicBurner.Core.Tests`. Expected: FAIL (no compila).
- [ ] **Step 3: Implementar** los tipos y `DiscLayoutBuilder.Build`. Convención:
  - **LBA 0 = index 1 de la pista 1.** El silencio inicial va dentro de la pista 1, así que su audio empieza en `InitialSilenceSectors`.
  - `AudioFrameOffset` es la posición en `IPcmImage`. La imagen empieza en LBA −150 (pregap) e incluye el silencio inicial y las pausas.
  - Redondeo de frontera sin pausa: `round(frames/588)`, con un mínimo de 1 sector. La parte fraccional pasa a la pista siguiente.
- [ ] **Step 4:** Run: `dotnet test tests/MusicBurner.Core.Tests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(core): model, DiscLayout and platform contracts`.

---

### Task 2: Transporte IMAPI2 y detección de unidades (Flujo A)

Implementa del diseño: §5 (IMAPI2, hilos), §5.1 y §9.1 (unidades).

**Files:**
- Create in `src/MusicBurner.Platform.Windows/`:
  - `Interop/Imapi2.cs`: declaraciones COM de `IDiscMaster2`, `IDiscRecorder2` e `IDiscRecorder2Ex`, con el orden de vtable completo.
  - `ImapiTransport.cs`
  - `ImapiDriveWatcher.cs`
  - `StaWorker.cs`: hilo MTA dedicado que crea y usa los objetos COM. Se llama `DriveWorker`.
- Create: `tools/MmcCapture/` (consola). Graba en JSON las respuestas reales de la unidad para INQUIRY, GET CONFIGURATION (completo), READ DISC INFORMATION, READ TOC/PMA/ATIP formatos 0, 4 (ATIP) y 5, GET PERFORMANCE (tipo 03h), MODE SENSE de las páginas 05h y 2Ah, y GET EVENT STATUS NOTIFICATION.
- Test: `tests/MusicBurner.Platform.Windows.Tests/ImapiTransportTests.cs` (marcado `[Trait("HW","true")]`).

**Interfaces:**
- Consumes: `IMmcTransport`, `IDriveWatcher`, `MmcResult`, `MmcSense` y `DriveId` (T1).
- Produces:
  - `ImapiDriveWatcher : IDriveWatcher`.
  - `ImapiTransport : IMmcTransport`, con `MaxTransferBytes = min(65536, IDiscRecorder2Ex.GetMaximumNonPageAlignedTransferSize())`.
  - Fixtures en `tests/fixtures/gu90n/*.json` con formato `{ "cdb": "hex", "dataIn": "hex", "sense": "hex" }`. Las consume `FakeTransport` en T4, T5 y T7.

- [ ] **Step 1:** Prueba HW `Execute_Inquiry_ReturnsHlDtSt`: INQUIRY (CDB `12 00 00 00 24 00`). Los bytes 8–15 deben contener `"HL-DT-ST"`.
- [ ] **Step 2:** Run: `dotnet test tests/MusicBurner.Platform.Windows.Tests --filter HW=true`. Expected: FAIL.
- [ ] **Step 3:** Implementar `ImapiTransport.Execute`:
  - Con `dataOut` no vacío → `SendCommandSendDataToDevice`.
  - Con `dataIn` no vacío → `SendCommandGetDataFromDevice`.
  - Sin datos → `SendCommandNoData`.
  - El timeout se pasa en segundos, redondeado hacia arriba. El sense se lee del buffer de 18 bytes que devuelve IMAPI.
  - Un `HRESULT` de error **con** sense devuelve `Ok=false`. Sin sense, lanza `OpticalException`.
  - Todas las llamadas se ejecutan en `DriveWorker`, un hilo MTA dedicado con cola de trabajos.
- [ ] **Step 4:** Implementar `ImapiDriveWatcher`:
  - Usa `MsftDiscMaster2` para enumerar unidades.
  - Escucha `DDiscMaster2Events.NotifyDeviceAdded/Removed`, que disparan `DrivesChanged`.
  - `DisplayName` = `VendorId ProductId (VolumePathNames[0])`.
- [ ] **Step 5:** Run: el filtro HW del Step 2. Expected: PASS con un disco presente o sin disco.
- [ ] **Step 6:** **[HW]** Ejecutar `tools/MmcCapture` con un CD-R en blanco, un CD-RW con datos y la bandeja vacía. Guardar las fixtures en `tests/fixtures/gu90n/{blank-cdr,used-cdrw,empty}/`.
- [ ] **Step 7:** Commit `feat(win): IMAPI2 MMC transport, drive watcher, capture tool + fixtures`.

---

### Task 3: Prueba de acceso sin administrador y límites del transporte (Flujo A)

**Files:**
- Modify: `tests/MusicBurner.Platform.Windows.Tests/ImapiTransportTests.cs`

- [ ] **Step 1:** Pruebas HW, ejecutadas desde una consola **sin elevar**:
  - `AcquireExclusive_NonAdmin_Succeeds`.
  - `ReadCd_27Sectors_Succeeds`: READ CD de 27 × 2352 = 63 504 bytes sobre un CD de audio cualquiera, o se marca `Skip` si no hay disco de audio.
  - `ReadCd_OverMaxTransfer_ReturnsErrorNotHang`.
- [ ] **Step 2:** Run: las pruebas HW. Expected: PASS. Anotar en el commit el `MaxTransferBytes` observado.
- [ ] **Step 3:** Commit `test(win): non-admin exclusive access and transfer limits`.

---

### Task 4: Motor MMC — comandos, sense y MediaInfoProvider (Flujo B)

Implementa del diseño: §9.1 y §6.4 (velocidades).

**Files:**
- Create in `src/MusicBurner.Optical/Mmc/`:
  - `Cdb.cs`: constructores estáticos de CDB para TEST UNIT READY, INQUIRY, GET CONFIGURATION, READ DISC INFORMATION, READ TOC/PMA/ATIP, READ ATIP, GET PERFORMANCE, MODE SENSE(10), MODE SELECT(10), SET CD SPEED, SEND OPC INFORMATION, PREVENT ALLOW MEDIUM REMOVAL, START STOP UNIT, SEND CUE SHEET, WRITE(10), READ CD, READ BUFFER CAPACITY, SYNCHRONIZE CACHE, BLANK, GET EVENT STATUS NOTIFICATION y REQUEST SENSE.
  - `SenseText.cs`
  - `MmcDevice.cs`: wrapper con métodos tipados sobre `IMmcTransport`.
  - `MediaInfoProvider.cs`
- Create: `tests/MusicBurner.Optical.Tests/FakeTransport.cs`, que reproduce las fixtures por CDB y registra los CDB enviados.
- Test:
  - `tests/MusicBurner.Optical.Tests/CdbTests.cs`
  - `tests/MusicBurner.Optical.Tests/MediaInfoProviderTests.cs`

**Interfaces:**
- Consumes: T1 (Optical) y las fixtures de T2. Si las fixtures aún no existen, se usan respuestas sintéticas mínimas definidas en el test, y se sustituyen al integrar.
- Produces:
  - `MmcDevice(IMmcTransport t)`, con métodos: `TestUnitReady()`, `GetConfiguration(ushort startFeature)`, `ReadDiscInformation()`, `ReadAtip()`, `ReadToc(byte format, byte track)`, `GetWriteSpeeds()`, `ModeSense(byte page)`, `ModeSelect(ReadOnlySpan<byte> page)`, `SetCdSpeed(int readKBs, int writeKBs)`, `SendOpc()`, `PreventRemoval(bool)`, `StartStop(bool eject)`, `SendCueSheet(ReadOnlySpan<byte>)`, `Write10(int lba, int sectors, ReadOnlySpan<byte> data)`, `ReadCd(int lba, int sectors, bool c2, Span<byte> dest)`, `ReadBufferCapacity()`, `SynchronizeCache(TimeSpan timeout)`, `Blank(byte type)` y `RequestSense()`.
  - Cada método lanza `OpticalException` con `SenseText.Describe(sense)` cuando `Ok=false`.
  - `MediaInfoProvider : IMediaInfoProvider`.
  - `FakeTransport` (público, dentro del proyecto de tests; lo reutiliza T7).

- [ ] **Step 1: Escribir las pruebas que fallan:**
  - `Cdb_Write10_EncodesNegativeLbaAsTwosComplement`: `Cdb.Write10(-11634, 1)[2..6]` = `FF FF D2 8E`.
  - `Cdb_ReadCd_SetsExpectedSectorTypeAnyAndUserData`: byte 1 = `0x00`, byte 9 = `0x10`; con C2, byte 9 = `0x12`.
  - `MediaInfo_BlankCdr_ReportsBlankCdRCdTextCapable` (fixture `blank-cdr`): `Kind=CdR`, `State=Blank`, `CdTextCapable=true` (002Eh byte 4 `0x6F`: SAO y R-W), `TestWriteCapable=true`, `BufeCapable=true`.
  - `MediaInfo_BlankCdr_CapacityFromAtipLastLeadOut`: `LastLeadOutLba` sale de READ DISC INFORMATION bytes 20–23 (MSF → LBA). Assert: el valor es igual al de la fixture y queda dentro de ±1000 de 359 843.
  - `MediaInfo_WriteSpeeds_RoundedToX`: los descriptores de 1800, 1199 y 750 sectores/s (en KB/s: 4234, 2821, 1764) dan `[24, 16, 10]`. Se convierten con `round(kBps / 176.4)`.
  - `MediaInfo_EmptyTray_ReturnsKindNone`: sense `02/3A/xx` da `MediaKind.None`.
  - `SenseText_MediumNotPresent_Spanish`: `Describe(new(2,0x3A,0))` contiene "No hay disco".
- [ ] **Step 2:** Run: `dotnet test tests/MusicBurner.Optical.Tests`. Expected: FAIL.
- [ ] **Step 3:** Implementar. Conversión MSF → LBA: `(m*60+s)*75+f − 150`, y para m ≥ 90 se resta 450 000 (LBA negativo del lead-in). Los textos de `SenseText` salen de `.resx` en `Optical`, en español e inglés.
- [ ] **Step 4:** Run: `dotnet test tests/MusicBurner.Optical.Tests`, en Windows y con `scripts/test-linux.sh`. Expected: PASS en ambos.
- [ ] **Step 5:** Commit `feat(optical): MMC command layer and media info provider`.

---

### Task 5: Motor MMC — cue sheet, quemado SAO y borrado (Flujo B)

Implementa del diseño: §9.3 y §9.4 (secuencia completa).

**Files:**
- Create in `src/MusicBurner.Optical/Burn/`:
  - `CueSheetBuilder.cs`
  - `SaoBurner.cs`
  - `QuickEraser.cs`
- Test:
  - `tests/MusicBurner.Optical.Tests/CueSheetBuilderTests.cs`
  - `tests/MusicBurner.Optical.Tests/SaoBurnerTests.cs`

**Interfaces:**
- Consumes: `MmcDevice` (T4), `DiscLayout`, `IPcmImage` y `CdTextBlock` (T1), y `CdTextEncoder.ToLeadInSectors(CdTextBlock) : byte[]` (T6, 96 bytes por sector). Hasta integrar T6 se usa un stub que devuelve `new byte[96]`.
- Produces:
  - `CueSheetBuilder.Build(DiscLayout l, bool hasCdText) : byte[]` (entradas de 8 bytes).
  - `SaoBurner : IDiscBurner`.
  - `QuickEraser : IDiscEraser`.
  - `BurnException : OpticalException` (en `Optical/Burn/`).

- [ ] **Step 1: Escribir las pruebas que fallan:**
  - `CueSheet_TwoTracks_NoCdText`. Layout de T1 con 2 pistas sin ISRC. Bytes esperados:
    ```
    01 00 00 00 00 00 00 00   lead-in, data form 00
    01 01 00 00 00 00 00 00   T1 index0 00:00:00
    01 01 01 00 00 00 02 00   T1 index1 00:02:00
    01 02 01 00 00 MM SS FF   T2 index1 (LBA 975+150 → MSF)
    01 AA 01 01 00 MM SS FF   lead-out
    ```
  - `CueSheet_WithCdText_LeadInDataForm41`: byte 3 de la primera entrada = `0x41`.
  - `CueSheet_IsrcTrack_EmitsAdr3Entries` y `CueSheet_Mcn_EmitsAdr2Entry`: verificar la estructura de MMC-6 §6.33 (SEND CUE SHEET) antes de fijar los bytes, y citar la sección en un comentario del test.
  - `CueSheet_PauseBeforeTrack2_EmitsIndex0Entry`.
  - `Burn_SendsCommandsInOrder`: con `FakeTransport`, la secuencia de opcodes es `00, 51 (READ DISC INFO), 43 (ATIP), BB, 55 (MODE SELECT p05 WriteType=2 SAO), 5D, 2A… (lead-in desde LeadInStartLba), 2A… (−150), 2A… (0..), 35, 1E`. `PREVENT` (`1E` con 1) va antes de los WRITE y `1E` con 0 después de `35`.
  - `Burn_ModeSelectPage05_SaoTestWriteBufe`: página 05h con byte 2 `= 0x02 | (testWrite?0x10:0) | (bufe?0x40:0)`.
  - `Burn_LeadInCyclesCdTextToFillLeadIn`: total de sectores de lead-in escritos = `−LeadInStartLba − 150`. Cada sector es igual a `leadIn[i % leadIn.Length]`.
  - `Burn_WriteChunks_NeverExceedMaxTransfer`: `MaxTransferBytes = 65536` implica como máximo 27 sectores por WRITE(10).
  - `Burn_TransportThrowsMidWrite_ReleasesExclusiveAndRethrowsBurnException` (Review Focus 3).
  - `Burn_Cancelled_StopsBetweenWritesAndThrowsOperationCanceled`.
  - `Burn_TestWrite_AfterwardsChecksDiscStillBlank`: el último comando es READ DISC INFORMATION. Si el estado no es `Blank`, lanza `BurnException("TestWriteNotHonored")`.
  - `Erase_SendsBlankMinimal`: CDB `A1 01 …` (tipo 1 = minimal), con timeout ≥ 10 min.
- [ ] **Step 2:** Run: `dotnet test tests/MusicBurner.Optical.Tests`. Expected: FAIL.
- [ ] **Step 3:** Implementar `SaoBurner.Burn` siguiendo §9.4, pasos 1–10.
  - Ritmo: antes de cada WRITE se consulta READ BUFFER CAPACITY cada 16 bloques; si hay < 20 % de buffer libre, se espera 50 ms.
  - Timeouts: 30 s por WRITE y 15 min para SYNCHRONIZE CACHE.
  - Progreso: `LeadIn` 0–5 %, `Program` 5–95 % y `Finalizing` 95–100 %.
- [ ] **Step 4:** Run: `dotnet test tests/MusicBurner.Optical.Tests`, en Windows y en Linux. Expected: PASS.
- [ ] **Step 5:** Commit `feat(optical): cue sheet, SAO burner with CD-Text lead-in, quick erase`.

---

### Task 6: Codificador CD-Text (Flujo C)

Implementa del diseño: §7.1 y §7.2.

**Files:**
- Create in `src/MusicBurner.Core/CdText/`:
  - `CdTextEncoder.cs`
  - `CdTextCrc.cs`
  - `GenreCodes.cs`
  - `Transliterator.cs`
  - `CdTextUsage.cs`
- Test: `tests/MusicBurner.Core.Tests/CdText/*.cs`

**Interfaces:**
- Consumes: `BurnProject`, `CdTextField` y `CdTextBlock` (T1).
- Produces:
  - `CdTextEncoder.Encode(BurnProject p, CdTextOptions o) : CdTextBlock`, con `CdTextOptions(byte LanguageCode = 0x0A, bool AsciiOnly = false)`.
  - `CdTextEncoder.ToLeadInSectors(CdTextBlock b) : byte[]`: múltiplo de 96 bytes, 4 packs por sector. Si el número de packs no es múltiplo de 4, se repite el bloque hasta que lo sea.
  - `CdTextEncoder.Decode(ReadOnlySpan<byte> packs) : IReadOnlyDictionary<(CdTextField,int track),string>`. Lo usa T7.
  - `CdTextUsage.Percent(BurnProject p, CdTextOptions o) : double`, donde 100 = 253 packs de texto.
  - `Transliterator.ToCharset(string s, bool asciiOnly) : (string text, bool changed)`.
  - `GenreCodes.FromText(string?) : ushort`, que devuelve 0x0001 ("sin definir") si no hay coincidencia.

- [ ] **Step 0:** Leer `libburn/doc/cdtext.txt` y MMC-3 Anexo J (o el código de `cdrecord`/`cdrtools` `cdtext.c` y `subchan.c`). Confirmar:
  - (a) el formato de cabecera del pack;
  - (b) el empaquetado de 18 bytes en 24 símbolos de 6 bits en el lead-in, **sin Reed-Solomon ni intercalado**;
  - (c) el contenido de SIZE_INFO.
  - Anotar la fuente y los resultados en un comentario de cabecera de `CdTextEncoder.cs`.
- [ ] **Step 1: Escribir las pruebas que fallan:**
  - `Crc_KnownPack_MatchesReference`: pack `80 00 00 00 "Noches de r"…`. El CRC se calcula con el algoritmo del Global Constraints y el vector de referencia sale de libburn (copiarlo en el test con su fuente).
  - `Encode_DiscAndTracks_TitlePacksInOrder`: la pista 0 (disco) es `"Noches de ruta"` y las pistas 1–2 son `"Luz de neón"` y `"Carretera vacía"`. Los packs 0x80 llevan secuencia 0,1,2…, terminadores `\0` y número de pista en el byte 1.
  - `Encode_SameAsPreviousTrack_UsesTab`: si el intérprete de la pista 2 es igual al de la pista 1, el texto de la pista 2 es `"\t\0"`.
  - `Encode_FieldUsedByOneTrack_AllTracksGetString`: todas las pistas reciben cadena (`"\0"` si está vacía).
  - `Encode_Genre_TwoByteCodePlusText`: `"Rock"` produce un pack 0x87 que empieza por el código de `GenreCodes` (big-endian) seguido de `"Rock\0"`.
  - `Encode_SizeInfo_ThreePacksAtEnd_LanguageCode0x0A`.
  - `Encode_Iso88591_KeepsAccents` (`"Ríos"` da los bytes `52 ED 6F 73`) y `Encode_AsciiOnly_Transliterates` (`"Ríos"` da `"Rios"`).
  - `Transliterate_Macron_ReturnsChanged` (`"ō"` da `"o"` y `changed=true`).
  - `Usage_Over253Packs_ReturnsOver100`.
  - `LeadInSectors_FourPacksPerSector_SixBitSymbols`: todos los bytes cumplen `(b & 0xC0) == 0` y la longitud es múltiplo de 96.
  - `Decode_RoundTrip_ReturnsSameStrings`.
- [ ] **Step 2:** Run: `dotnet test tests/MusicBurner.Core.Tests --filter CdText`. Expected: FAIL.
- [ ] **Step 3:** Implementar según el Step 0. El valor efectivo de cada pista viene de `BurnProject.Effective`.
- [ ] **Step 4:** Run: el mismo filtro, en Windows y en Linux. Expected: PASS.
- [ ] **Step 5:** Commit `feat(core): CD-Text encoder/decoder, genre codes, transliteration, usage`.

---

### Task 7: Verificador (Flujo C)

Implementa del diseño: §9.5.

**Files:**
- Create in `src/MusicBurner.Optical/Verify/`:
  - `DiscVerifier.cs`
  - `OffsetFinder.cs`
  - `MediaRefresher.cs`
- Test: `tests/MusicBurner.Optical.Tests/Verify/*.cs`

**Interfaces:**
- Consumes: `MmcDevice` (T4), `FakeTransport` (T4), `CdTextEncoder.Decode` (T6) y los tipos de T1.
- Produces:
  - `DiscVerifier : IDiscVerifier`.
  - `MediaRefresher.Refresh(MmcDevice d, TimeSpan timeout) : RefreshResult { TocReady, NeedsReload }`.
  - `OffsetFinder.Find(ReadOnlySpan<short> expected, ReadOnlySpan<short> read, int windowSamples) : int?`.

- [ ] **Step 1: Escribir las pruebas que fallan:**
  - `OffsetFinder_AnchorsOnFirstNonSilentBlock`: los primeros 5 s de lo esperado son silencio y luego hay ruido. La lectura está desplazada +667 muestras. Assert: `Find` devuelve 667.
  - `OffsetFinder_AllSilent_ReturnsNull`.
  - `Verify_PerfectRead_AllTracksOk`: `FakeTransport` sirve la imagen desplazada 667 muestras. Assert: `Ok`, `ReadOffsetSamples=667`.
  - `Verify_OneAlteredSector_ReportsTrackWithDifferingSectors1`.
  - `Verify_C2Flags_CountedPerTrack`.
  - `Verify_SilentTrack_CheckedAsSilenceWithoutOffset`.
  - `Verify_CdTextUnreadable_NotVerifiableNotError`: READ TOC formato 5 devuelve sense `05/24/00`, que da `CdTextVerify.NotVerifiable` y `Ok=true`.
  - `Verify_TocMismatch_TocOkFalse`.
  - `Verify_ReadChunks_NeverExceedMaxTransfer`: con C2 se usan 2646 bytes por sector, como máximo 24 sectores en 64 KB.
  - `Refresh_TocAppearsAfterRetries_TocReady` y `Refresh_StillBlankAfterTimeout_NeedsReload`.
- [ ] **Step 2:** Run: `dotnet test tests/MusicBurner.Optical.Tests --filter Verify`. Expected: FAIL.
- [ ] **Step 3:** Implementar.
  - Ventana de búsqueda del desfase: ±5 sectores = ±2940 muestras.
  - Se excluyen `|offset|` muestras en cada extremo del disco.
  - CRC32 por pista con `System.IO.Hashing.Crc32`, paquete fijado en CPM.
- [ ] **Step 4:** Run: el mismo filtro, en Windows y en Linux. Expected: PASS.
- [ ] **Step 5:** Commit `feat(optical): post-burn verifier with offset detection and media refresh`.

---

### Task 8: FFmpeg nativo mínimo y carga desde el single-file (Flujo D)

Implementa del diseño: §5 (FFmpeg) y §10.

**Files:**
- Create:
  - `native/ffmpeg/build-win-x64.sh`: cross-compilación con MinGW en WSL o MSYS2. Fija una versión de FFmpeg con su SHA256.
  - `native/ffmpeg/README.md`
  - `src/MusicBurner.Audio/Native/FfmpegLoader.cs`
  - `src/MusicBurner.Audio/runtimes/win-x64/native/*.dll`, con el binario confirmado vía Git LFS o anotado en `.gitattributes`.
- Test: `tests/MusicBurner.Audio.Tests/FfmpegLoaderTests.cs`

**Interfaces:**
- Produces: `FfmpegLoader.EnsureLoaded() : string`, que devuelve la versión, por ejemplo `"7.1"`. Es idempotente y lanza `AudioBackendException` con un mensaje claro si falla.

- [ ] **Step 1:** Escribir `build-win-x64.sh` con `--disable-everything --disable-gpl --disable-nonfree --disable-programs --disable-avfilter --disable-network --enable-shared --enable-decoder=mp3float,mp3,flac,pcm_s16le,pcm_s24le,pcm_s32le,pcm_f32le,wmav1,wmav2,wmapro,wmalossless --enable-demuxer=mp3,flac,wav,asf --enable-parser=mpegaudio,flac --enable-protocol=file --enable-swresample`.
  - El builder elige la opción (a) o (b) del diseño (§5). Si es (a), añade un paso que enlace las bibliotecas estáticas en un solo `mbffmpeg.dll`.
- [ ] **Step 2:** Run: `wsl -d Ubuntu-26.04 -- bash native/ffmpeg/build-win-x64.sh`. Expected: las DLL en `native/ffmpeg/out/win-x64/`, y `ffmpeg -L` (o la cabecera de licencia en `config.h`) muestra LGPL.
- [ ] **Step 3:** Prueba `EnsureLoaded_ReturnsVersion` (Windows).
- [ ] **Step 4:** Implementar `FfmpegLoader`:
  - Ruta de búsqueda: `AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES")` y luego `AppContext.BaseDirectory`.
  - Asigna `ffmpeg.RootPath`, o registra el `DllImportResolver` si se eligió (a).
- [ ] **Step 5:** Run: `dotnet test tests/MusicBurner.Audio.Tests --filter Ffmpeg`. Expected: PASS.
- [ ] **Step 6:** Commit `build(audio): minimal LGPL FFmpeg for win-x64 and loader`.

---

### Task 9: Pipeline de audio e imagen PCM (Flujo D)

Implementa del diseño: §8.

**Files:**
- Create in `src/MusicBurner.Audio/`:
  - `AudioProbe.cs`
  - `TrackDecoder.cs`
  - `PcmImageBuilder.cs`
  - `FilePcmImage.cs`
  - `TpdfDither.cs`
  - `UnsupportedAudioException.cs`
- Create: `tests/MusicBurner.Audio.Tests/fixtures/`: archivos pequeños generados por un script en `tests/MusicBurner.Audio.Tests/fixtures/make.sh`. Son un seno de 1 kHz de 2 s y ruido, en estos formatos:
  - MP3 LAME con encabezado Xing;
  - MP3 sin encabezado;
  - FLAC 16/44.1;
  - FLAC 24/96;
  - WAV 16/44.1 mono;
  - WMA.
- Test: `tests/MusicBurner.Audio.Tests/PipelineTests.cs`

**Interfaces:**
- Consumes: `FfmpegLoader` (T8), `BurnProject`, `DiscLayout` e `IPcmImage` (T1), y `ReplayGainCalculator` (T10, opcional; antes de integrarlo se usa ganancia 1.0).
- Produces:
  - `AudioProbe.Probe(string path) : AudioInfo(long Frames44k, int SampleRate, int Bits, int Channels, string Codec, bool HasGaplessInfo)`. Lanza `UnsupportedAudioException` si el formato no está soportado, si es un WMA con DRM o si el archivo está corrupto.
  - `PcmImageBuilder.Build(BurnProject p, DiscLayout l, PipelineOptions o, string tempDir, IProgress<double> pr, CancellationToken ct) : FilePcmImage`, con `PipelineOptions(ReplayGainMode Mode /*Off,Album,Track*/)`.
  - `FilePcmImage : IPcmImage, IDisposable`: el archivo `*.mbimg` se borra en `Dispose`.
  - `PcmImageBuilder.RequiredBytes(DiscLayout l) : long`.

- [ ] **Step 1: Escribir las pruebas que fallan:**
  - `Probe_Mp3WithLame_FramesExactlyMatchOriginal`: el MP3 LAME de 2 s da `Frames44k == 88200`.
  - `Probe_Mp3NoLame_AcceptedHasGaplessFalse`.
  - `Open_DrmWma_ThrowsUnsupportedAudioException`: usar un ASF con el objeto `Content Encryption` sintético (generado en `make.sh`). Cubre Review Focus 4.
  - `Open_TruncatedFlac_ThrowsUnsupportedAudioException`.
  - `Build_Flac16_44k_BitExactPassthrough`: las muestras de la imagen son idénticas a las del decodificador (sin dither).
  - `Build_Flac24_96k_Resampled_DeterministicWithSeed`: dos construcciones con la misma `DitherSeed` dan el mismo SHA256, y con otra semilla dan otro.
  - `Build_MonoWav_DuplicatedToBothChannels`.
  - `Build_LayoutSilence_PregapAndInitialSilenceAreZero`: los primeros `(150+225)·588` frames son cero.
  - `Build_ContiguousTracks_NoResetAtBoundary`: dos FLAC 24/96 contiguos de un seno continuo cortado en dos. En la frontera, `|s[n]−s[n−1]|` es menor que el umbral calculado a partir del seno (no hay clic).
- [ ] **Step 2:** Run: `dotnet test tests/MusicBurner.Audio.Tests`. Expected: FAIL.
- [ ] **Step 3:** Implementar.
  - Gapless: se pasa `pkt_timebase` al decodificador y se respeta `AV_FRAME_DATA_SKIP_SAMPLES`.
  - Remuestreo: `swr` con `filter_size=64` y `phase_shift=10`, en formato float.
  - La ruta bit-exacta aplica cuando la fuente es s16, 44 100 Hz, estéreo y no hay ganancia.
  - Un único `SwrContext` y un único estado de dither por grupo contiguo de pistas con el mismo formato de entrada.
  - TPDF con `System.Random(seed)`.
- [ ] **Step 4:** Run: `dotnet test tests/MusicBurner.Audio.Tests`, en Windows y en Linux. En Linux las pruebas que necesitan FFmpeg se saltan con `[SkippableFact]` si no está la `.so`. Expected: PASS en Windows.
- [ ] **Step 5:** Commit `feat(audio): decode pipeline, gapless, bit-exact path, resample, dither, PCM image`.

---

### Task 10: ReplayGain EBU R128 (Flujo D)

**Files:**
- Create: `src/MusicBurner.Audio/Loudness/R128Meter.cs`, `ReplayGainCalculator.cs`
- Test: `tests/MusicBurner.Audio.Tests/LoudnessTests.cs`

**Interfaces:**
- Produces:
  - `R128Meter.IntegratedLufs(IEnumerable<float[]> interleavedStereoBlocks, int sampleRate) : double` (BS.1770-4: K-weighting, bloques de 400 ms con solapamiento del 75 %, gates absoluto de −70 LUFS y relativo de −10 LU).
  - `ReplayGainCalculator.GainDb(...)`: target −18 LUFS (RG2), limitada para que `peak·10^(g/20) ≤ 1.0`. Usa los tags `REPLAYGAIN_*` si existen.

- [ ] **Step 1:** Pruebas:
  - `R128_Sine1kHz_Minus20dBFS_Approximately_Minus23LUFS` (±0,1, valor de la referencia EBU Tech 3341 para un seno de 1 kHz estéreo).
  - `Gain_LimitedByPeak`.
  - `Gain_UsesExistingTags`.
- [ ] **Step 2:** Run: `dotnet test tests/MusicBurner.Audio.Tests --filter Loudness`. Expected: FAIL.
- [ ] **Step 3:** Implementar.
- [ ] **Step 4:** Run: el mismo filtro. Expected: PASS.
- [ ] **Step 5:** Commit `feat(audio): EBU R128 meter and ReplayGain`.

---

### Task 11: Tags — lectura y escritura (Flujo E)

Implementa del diseño: §7.1 y §11.2.

**Files:**
- Create in `src/MusicBurner.Tags/`:
  - `TagReader.cs`
  - `TagWriter.cs`
  - `TagMapping.cs`
- Test: `tests/MusicBurner.Tags.Tests/*.cs`, con fixtures copiadas de T9 (o generadas en el propio test con TagLib#).

**Interfaces:**
- Consumes: `CdTextField` y `TrackItem` (T1).
- Produces:
  - `TagReader.Read(string path) : TrackTags(IReadOnlyDictionary<CdTextField,string> CdText, IReadOnlyDictionary<string,string> Extra, string? AlbumTitle, string? AlbumArtist, string? Upc, double? RgTrackGain, double? RgAlbumGain, double? RgTrackPeak)`.
  - `TagWriter.Write(string path, IReadOnlyDictionary<CdTextField,string?> cdText, IReadOnlyDictionary<string,string?> extra)`: conserva la versión de ID3 existente.
  - `DiscDefaults.FromTracks(IEnumerable<TrackTags>) : IDictionary<CdTextField,string?>`: el valor más común; si falta el artista del álbum, el artista común a todas las pistas.

- [ ] **Step 1:** Pruebas, una por fila de la tabla de §7.1 y formato:
  - `Read_Id3_MapsTpe2ToAlbumArtist`, `Read_Vorbis_MapsLyricist`, `Read_Asf_MapsWmComposer`…
  - `Write_Id3v23File_StaysV23`.
  - `Write_Flac_RoundTripsExtraYear`.
  - `DiscDefaults_MostCommonPerformer`.
  - `DiscDefaults_NoAlbumArtist_UsesCommonArtist`.
- [ ] **Step 2:** Run: `dotnet test tests/MusicBurner.Tags.Tests`. Expected: FAIL.
- [ ] **Step 3:** Implementar con TagLib#. Mapeo de ARRANGER en ID3: `TIPL` con rol "arranger" si existe; si no, `TPE4`.
- [ ] **Step 4:** Run: el mismo comando, en Windows y en Linux. Expected: PASS.
- [ ] **Step 5:** Commit `feat(tags): read/write mapping to CD-Text fields`.

---

### Task 12: Archivo de proyecto `.mbproj` (Flujo E)

Implementa del diseño: §11.3.

**Files:**
- Create: `src/MusicBurner.Core/Project/ProjectFile.cs`, `ProjectDto.cs`
- Test: `tests/MusicBurner.Core.Tests/Project/ProjectFileTests.cs`

**Interfaces:**
- Produces:
  - `ProjectFile.Save(BurnProject p, BurnSettingsSnapshot s, string path)`.
  - `ProjectFile.Load(string path) : (BurnProject, BurnSettingsSnapshot)`, con `BurnSettingsSnapshot(int SpeedX, int DefaultPauseSectors, int InitialSilenceSectors, ReplayGainMode Rg, bool Verify, int Copies, byte CdTextLanguage, bool AsciiOnly)`.
  - JSON con `"version": 1` y rutas relativas al `.mbproj` con `/`.

- [ ] **Step 1:** Pruebas:
  - `SaveLoad_RoundTrip_PreservesInheritanceOwnVsInherited`.
  - `Save_PathsRelativeWithForwardSlash`.
  - `Load_MissingFile_MarksTrackMissing` (Review Focus 1).
  - `Load_FutureVersion_ThrowsClearError`.
- [ ] **Step 2:** Run: `dotnet test tests/MusicBurner.Core.Tests --filter Project`. Expected: FAIL.
- [ ] **Step 3:** Implementar con `System.Text.Json`.
- [ ] **Step 4:** Run: el mismo filtro, en Windows y en Linux. Expected: PASS.
- [ ] **Step 5:** Commit `feat(core): .mbproj project file`.

---

### Task 13: App — esqueleto, DI, temas, i18n y configuración (Flujo F)

Implementa del diseño: §6.1, §6.5, §6.6, §3 (configuración portable) y §11.5.

**Files:**
- Create in `src/MusicBurner.App/`:
  - `Program.cs`
  - `App.axaml(.cs)`
  - `Composition.cs`: DI que registra las implementaciones reales en Windows y las simuladas con `--demo`.
  - `Settings/AppSettings.cs`
  - `Settings/SettingsStore.cs`
  - `Themes/HifiDark.axaml`
  - `Themes/HifiLight.axaml`
  - `Themes/Shared.axaml`
  - `Assets/Fonts/` (Inter, DSEG7 Classic y Share Tech Mono, con sus `OFL.txt`)
  - `Resources/Strings.resx`
  - `Resources/Strings.es.resx`
  - `Fakes/` (`FakeDriveWatcher`, `FakeMediaInfo`, `FakeBurner`, `FakeVerifier`)
- Test: `tests/MusicBurner.App.Tests/SettingsStoreTests.cs`, `LocalizationTests.cs`

**Interfaces:**
- Consumes: las interfaces de T1.
- Produces:
  - `AppSettings`: tema (`Dark` por defecto), `LcdColor "#FF3B2F"`, `AccentColor "#D4281C"`, idioma de la UI (`es` si la cultura es `es-*`, si no `en`), velocidad (16), `PauseSectors` (0), `InitialSilenceSectors` (225), ReplayGain (Off), `TestWrite` (false), `Copies` (1), `Verify` (true), `CdTextLanguage` (0x0A), `AsciiOnly` (false).
  - `SettingsStore.Load()/Save()`: primero junto al exe y, como respaldo, en `ApplicationData`. Propiedad `UsingFallback`.
  - Recursos de tema `LcdBrush` y `AccentBrush`, enlazados a la configuración.

- [ ] **Step 1:** Pruebas:
  - `Load_NoFile_ReturnsDefaults`: assert de todos los valores por defecto anteriores.
  - `Save_ExeDirReadOnly_FallsBackToAppData`.
  - `AllResxKeys_ExistInBothLanguages`.
- [ ] **Step 2:** Run: `dotnet test tests/MusicBurner.App.Tests`. Expected: FAIL.
- [ ] **Step 3:** Implementar. La ventana usa la barra de título del sistema, con tamaño mínimo para 5 filas de tabla. Los temas siguen `hifi-v3.html`.
- [ ] **Step 4:** Run: las pruebas, más `dotnet run --project src/MusicBurner.App -- --demo`. Expected: PASS, y la ventana abre en tema oscuro con los recursos rojos.
- [ ] **Step 5:** Commit `feat(app): shell, DI, hi-fi themes, fonts, i18n, portable settings`.

---

### Task 14: Control LCD (Flujo F)

Implementa del diseño: §6.2.

**Files:**
- Create: `src/MusicBurner.App/Controls/LcdPanel.axaml(.cs)`, `Controls/MinuteRuler.cs`, `ViewModels/LcdViewModel.cs`
- Test: `tests/MusicBurner.App.Tests/LcdViewModelTests.cs`, `MinuteRulerTests.cs`

**Interfaces:**
- Consumes: `MediaInfo` (T1) y `AppSettings` (T13).
- Produces:
  - `LcdViewModel`, con `StatusLine`, `TimeText`, `AlbumLine`, `FillFraction`, `BottomLine`, `State : LcdState { NoDisc, Ready, EraseRw, Unusable, Over, CdTextOver, Rec, Verify, VerifyOk, VerifyErr, InsertDisc, CloseTray }`.
  - `Update(MediaInfo?, long usedSectors, double cdTextPercent, int tracks, int initialSilenceS, TimeSpan estimate)`.
  - `MinuteRuler.Ticks(double capacityMinutes) : IReadOnlyList<Tick(double Minute, bool Major, string? Label)>`.

- [ ] **Step 1:** Pruebas:
  - `Ruler_80min_MinorEvery5_LabelEvery10_FinalTick79`: la última marca tiene `Label="79 min"`, para una capacidad de 359 843 sectores (79,95 min).
  - `Ruler_MiniCd24_LabelEvery4`.
  - `Ruler_LastRegularLabelHiddenIfWithin4MinOfFinal`.
  - `Lcd_NoMedia_StateNoDisc_CapacityAssumed80`.
  - `Lcd_UsedOverCapacity_StateOver_TextPlusMmSs`: `"OVER +2:14"`.
  - `Lcd_CdTextOver100_StateCdTextOver`.
  - `Lcd_TimeText_Format`: `"57:10 / 79:57"`.
- [ ] **Step 2:** Run: `dotnet test tests/MusicBurner.App.Tests --filter Lcd|Ruler`. Expected: FAIL.
- [ ] **Step 3:** Implementar.
  - Marcas a la mitad de tamaño: menores de 2,5 px y mayores de 4,5 px, según `hifi-v3.html`.
  - Barra sólida.
  - Parpadeo en el estado OVER.
  - Fuentes: DSEG7 para el tiempo y Share Tech Mono para el texto.
- [ ] **Step 4:** Run: el mismo filtro. Expected: PASS. Revisar visualmente con `--demo`.
- [ ] **Step 5:** Commit `feat(app): LCD panel with minute ruler and states`.

---

### Task 15: Tabla de pistas, cabecera, herencia, relleno e importación (Flujo F)

Implementa del diseño: §6.1 (puntos 2 y 3) y §6.3.

**Files:**
- Create: `src/MusicBurner.App/ViewModels/TrackListViewModel.cs`, `TrackRowViewModel.cs`, `AlbumHeaderViewModel.cs`, `Views/TrackTable.axaml(.cs)`, `Views/AlbumHeader.axaml(.cs)`, `Services/ImportService.cs`
- Test: `tests/MusicBurner.App.Tests/TrackListViewModelTests.cs`, `ImportServiceTests.cs`

**Interfaces:**
- Consumes: `BurnProject` (T1), `TagReader` y `DiscDefaults` (T11), `AudioProbe` (T9), y `Transliterator` y `CdTextUsage` (T6).
- Produces:
  - `TrackListViewModel`, con `FillDown(CdTextField f, IList<TrackRowViewModel> sel)`, `ApplyToSelection(CdTextField f, string v, …)`, `CopyAlbumPerformer(sel)`, `Clear(f, sel)`, `Move(int from, int to)` y `ExtraVisible`.
  - `TrackRowViewModel.IsInherited(CdTextField)` y `HasCharsetWarning(CdTextField)`.
  - `ImportService.Import(IEnumerable<string> paths) : ImportResult(IReadOnlyList<TrackItem> Added, IReadOnlyList<(string Path, string Reason)> Rejected)`: las carpetas se recorren en orden natural de nombre.

- [ ] **Step 1:** Pruebas:
  - `EditHeaderComposer_UpdatesInheritedRowsOnly`.
  - `ClearCell_RevertsToInherited`.
  - `FillDown_CopiesFirstSelectedValue_NoLink`: cambiar después la fila 1 no cambia las demás.
  - `CopyAlbumPerformer_SetsOwnValue`.
  - `CharsetWarning_NonLatin1_True`.
  - `Import_MixedValidAndInvalid_AddsValidReportsInvalid` (Review Focus 4).
  - `Import_Folder_NaturalOrder` (`2.mp3` antes que `10.mp3`).
  - `Import_FirstTracks_SetDiscDefaultsFromTags`.
- [ ] **Step 2:** Run: `dotnet test tests/MusicBurner.App.Tests --filter TrackList|Import`. Expected: FAIL.
- [ ] **Step 3:** Implementar con el `DataGrid` de Avalonia (edición por celda, selección múltiple, Ctrl+D y menú contextual), arrastrar y soltar archivos y carpetas, y reordenar filas. Valor heredado en gris cursiva.
- [ ] **Step 4:** Run: el mismo filtro. Expected: PASS. Revisión visual con `--demo`: al menos 5 filas visibles, y la tabla crece con la ventana.
- [ ] **Step 5:** Commit `feat(app): editable track table, album header inheritance, fill, import`.

---

### Task 16: Barra de acciones, selector de velocidad y Opciones (Flujo F)

Implementa del diseño: §6.1 (puntos 4 y 5), §6.4 y §6.6.

**Files:**
- Create: `src/MusicBurner.App/ViewModels/ActionBarViewModel.cs`, `SpeedOption.cs`, `OptionsViewModel.cs`, `Views/ActionBar.axaml`, `Views/OptionsWindow.axaml`
- Test: `tests/MusicBurner.App.Tests/SpeedOptionsTests.cs`, `OptionsViewModelTests.cs`

**Interfaces:**
- Produces:
  - `SpeedOption.FromDrive(IReadOnlyList<int> speedsX, int preferred = 16) : (IReadOnlyList<SpeedOption> Items, SpeedOption Default)`, con `SpeedOption(int X, string LabelKey)`. Las claves son `SpeedSafest` para la más baja, `SpeedRecommended` para la de por defecto y `SpeedMax` para la más alta.
  - `OptionsViewModel` cubre todo §6.6, con "Restablecer colores" e idioma, y además el selector de grabadora (§9.1) cuando `IDriveWatcher.Drives.Count > 1`.
  - `ActionBarViewModel.EjectCommand`: llama a `MmcDevice.StartStop(eject: true)` y se desactiva durante el quemado.

- [ ] **Step 1:** Pruebas:
  - `FromDrive_24_16_10_Default16_Labels`.
  - `FromDrive_No16_DefaultsToNearestBelow`: `[24, 12, 8]` da 12.
  - `FromDrive_SingleSpeed_LabelRecommended`.
  - `Options_ResetColors_RestoresDefaults`.
  - `Options_ThemeChange_PersistsToSettings`.
  - `Options_TwoDrives_ShowsDriveSelector_SelectionPersists`.
  - `Eject_DisabledWhileBurning`.
- [ ] **Step 2:** Run: `dotnet test tests/MusicBurner.App.Tests --filter Speed|Options`. Expected: FAIL.
- [ ] **Step 3:** Implementar.
  - El selector de tema **solo** está en Opciones.
  - La barra inferior tiene `⚙ Opciones` y el estado de la unidad.
  - El desplegable `16x ▾` no muestra tiempos.
- [ ] **Step 4:** Run: el mismo filtro. Expected: PASS.
- [ ] **Step 5:** Commit `feat(app): action bar, speed dropdown, options window`.

---

### Task 17: Orquestación de quemado (integración, agente principal)

Implementa del diseño: §6.2 (estados y estimación), §8 (imagen temporal), §9.3, §9.5 (flujo) y la escritura de tags (§11.2).

**Files:**
- Create: `src/MusicBurner.App/Services/BurnCoordinator.cs`, `Services/DriveMonitor.cs`, `Services/TagSaveService.cs`
- Modify: `src/MusicBurner.App/Composition.cs`, que pasa a usar las implementaciones reales: `ImapiDriveWatcher`, `MediaInfoProvider`, `SaoBurner`, `QuickEraser`, `DiscVerifier`, `PcmImageBuilder` y `CdTextEncoder`.
- Test: `tests/MusicBurner.App.Tests/BurnCoordinatorTests.cs`, con todas las interfaces simuladas.

**Interfaces:**
- Produces:
  - `BurnCoordinator.RunAsync(BurnProject p, AppSettings s, IProgress<LcdUpdate> ui, CancellationToken ct) : Task<BurnOutcome>`. Corre en `DriveWorker`.
  - `DriveMonitor`: sondea cada 2 s y emite `MediaChanged`.
  - `TagSaveService.SaveAll(BurnProject p)`: el botón "Guardar tags en archivos" pide confirmación antes.

- [ ] **Step 1:** Pruebas:
  - `Rec_RevalidatesMediaAtPress` (Review Focus 2): el disco cambia a Mini CD justo antes de REC, lo que da `OverCapacity` y no llama a `Burn`.
  - `Burn_InsufficientTempSpace_BlocksBeforeWriting` (Review Focus 5).
  - `Burn_Failure_DeletesTempImage` (Review Focus 3).
  - `Burn_CdTextOver100_Blocked`.
  - `Burn_TooManyTracksOrShortTrack_Blocked`.
  - `Burn_NotCdTextCapable_BurnsWithoutCdTextAfterWarning`.
  - `Burn_UsedCdrw_AsksEraseThenBurns`.
  - `Burn_Copies3_EjectsAndWaitsForBlankBetween`.
  - `Burn_VerifyOn_RefreshNeedsReload_ShowsCloseTrayThenVerifies`.
  - `Burn_TestWriteNotHonored_ShowsMessageAndHidesOptionForDrive`.
  - `Estimate_IncludesVerify`: la estimación es `sectores/(X·75)` + 30 s de lead-in/out + lectura a la velocidad máxima de lectura.
- [ ] **Step 2:** Run: `dotnet test tests/MusicBurner.App.Tests --filter Burn|Rec|Estimate`. Expected: FAIL.
- [ ] **Step 3:** Implementar la secuencia en este orden:
  1. validar;
  2. comprobar el espacio libre (`PcmImageBuilder.RequiredBytes` contra `DriveInfo(tempDir).AvailableFreeSpace`);
  3. construir la imagen;
  4. borrar el disco si hace falta;
  5. quemar;
  6. refrescar el medio y verificar;
  7. repetir por cada copia;
  8. hacer `Dispose` de la imagen.
- [ ] **Step 4:** Run: el mismo filtro. Expected: PASS.
- [ ] **Step 5:** Commit `feat(app): burn orchestration, media monitoring, tag saving`.

---

### Task 18: Spike de quemado real **[HW]**

Implementa del diseño: §9.4 (primer hito). Se ejecuta en cuanto T2, T3, T5 y T6 estén integrados en `main`, antes de T17 si es posible.

**Files:**
- Create: `tools/BurnSpike/Program.cs`. Consola que, a partir de 3 WAV de prueba y CD-Text fijo, construye `DiscLayout`, `CdTextBlock` y la imagen, y llama a `SaoBurner` sobre `ImapiTransport`.
- Create: `docs/superpowers/spikes/2026-xx-burn-spike.md`, con los resultados.

- [ ] **Step 1:** **[HW]** En un CD-RW, simulación (`TestWrite=true`). Expected: termina sin error y READ DISC INFORMATION indica que el disco sigue en blanco. Si no, se anota "simulación no respetada".
- [ ] **Step 2:** **[HW]** En un CD-RW, quemado real a 16x desde una consola **sin elevar**. Expected: sin error.
- [ ] **Step 3:** **[HW]** Leer el CD-Text con READ TOC formato 5 (por ejemplo, con `tools/MmcCapture`). Expected: los packs son iguales a los enviados.
- [ ] **Step 4:** **[HW]** El usuario prueba el disco en un reproductor con CD-Text (auto o hi-fi). Expected: muestra el álbum y los títulos, y la primera pista no se corta.
- [ ] **Step 5:** **[HW]** Ejecutar `DiscVerifier` sobre el disco. Expected: `VerifyReport.Ok`, y se anota `ReadOffsetSamples`.
- [ ] **Step 6:** Documentar los resultados y el `MaxTransferBytes` real. Si falla el Step 2 o el 3, activar la tarea TF.
- [ ] **Step 7:** Commit `docs: burn spike results`.

---

### Task TF (condicional): respaldo `IRawCDImageCreator`

Solo si T18 falla en los Steps 2 o 3. Implementa del diseño: §9.4, respaldo (a), y si (a) tampoco sirve, (b).

**Files:**
- Create: `src/MusicBurner.Platform.Windows/ImapiRawBurner.cs` (`IDiscBurner`).

- [ ] **Step 1:** Prueba HW `RawImage_WithRwGenerator_CdTextReadable`: CD-RW, `IRawCDImageCreator` y `AddSubcodeRWGenerator` con un `IStream` que entrega `ToLeadInSectors` en ciclo.
  - Confirmar primero que el R–W cubre el lead-in. Expected: READ TOC formato 5 devuelve los packs.
- [ ] **Step 2:** Si (a) falla, implementar (b) `MsftDiscFormat2RawCD` con `WriteMedia2`. La TOC del lead-in lleva A0, A1, A2 y las pistas, cada una ×3, y el lead-out ocupa ≥ 6750 sectores. Probar `IS_RAW` e `IS_COOKED`.
- [ ] **Step 3:** Registrar el burner elegido en `Composition.cs`. Commit.

---

### Task 19: Publicación single-file y avisos de licencias

Implementa del diseño: §3 y §10.

**Files:**
- Create: `THIRD-PARTY-NOTICES.md`, `scripts/publish-win.ps1`
- Modify: `src/MusicBurner.App/MusicBurner.App.csproj` (propiedades de publicación, ícono y versión)

- [ ] **Step 1:** `publish-win.ps1`: `dotnet publish src/MusicBurner.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o out/win-x64`.
- [ ] **Step 2:** Run: el script. Expected: un único `MusicBurner.exe` en `out/win-x64` (más `.pdb` opcional), de 40–80 MB.
- [ ] **Step 3:** `THIRD-PARTY-NOTICES.md` con Avalonia, CommunityToolkit.Mvvm, TagLibSharp, FFmpeg (LGPL, con la versión y la configuración de compilación), FFmpeg.AutoGen (licencia verificada), SkiaSharp, HarfBuzzSharp, ANGLE, Inter, DSEG y Share Tech Mono.
- [ ] **Step 4:** **Máquina limpia**: copiar el `.exe` a una cuenta de usuario Windows nueva o a Windows Sandbox, sin .NET, y abrirlo. Expected: abre, `FfmpegLoader` carga e importar un FLAC muestra su duración. Si la carpeta del exe es de solo lectura, la configuración va a `ApplicationData`.
- [ ] **Step 5:** Commit `build: single-file publish and third-party notices`.

---

### Task 20: Prueba de aceptación v1 **[HW]**

- [ ] **Step 1:** **[HW]** Con el `.exe` publicado: importar un álbum FLAC de unas 12 pistas, editar el compositor del álbum, rellenar hacia abajo, guardar y reabrir el `.mbproj`.
- [ ] **Step 2:** **[HW]** Quemar en un CD-R a 16x, con verificación. Expected: `VERIFY OK`.
- [ ] **Step 3:** **[HW]** Probar el disco en un reproductor con CD-Text. Expected: los títulos se ven y no hay corte inicial.
- [ ] **Step 4:** **[HW]** Repetir con un Mini CD (si hay disponible) y con un CD-RW usado: borrado, quemado y verificación.
- [ ] **Step 5:** Revisión final del branch completo por un subagente **Fable**, con el diseño y el diff, y luego corregir lo que encuentre.
- [ ] **Step 6:** Commit y tag `v1.0.0`.
