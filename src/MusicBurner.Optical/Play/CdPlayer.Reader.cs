using System.Buffers.Binary;
using System.Runtime.InteropServices;
using MusicBurner.Core.Audio;
using MusicBurner.Core.CdText;
using MusicBurner.Optical.Mmc;
using MusicBurner.Optical.Read;
using MusicBurner.Optical.Verify;

namespace MusicBurner.Optical.Play;

// Reader thread of CdPlayer: command loop, disc load/unload, read-ahead into the ring. Only this thread touches the drive.
public sealed partial class CdPlayer
{
    private void Run()
    {
        while (true)
        {
            try
            {
                if (!Step())
                {
                    break;
                }
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested)
            {
                break;
            }
            catch (MediumLostException)
            {
                DiscLost();
            }
#pragma warning disable CA1031 // the reader thread must survive anything; the UI gets an alert instead
            catch (Exception)
#pragma warning restore CA1031
            {
                PlaybackFailed();
            }
        }

        StopOutput();
        if (_speedSet)
        {
            RestoreSpeed();
        }

        CloseDevice();
    }

    // One unit of work; false on shutdown.
    private bool Step()
    {
        while (_commands.Reader.TryRead(out var command))
        {
            if (command.Kind == CommandKind.Shutdown)
            {
                _cts.Cancel();
                return false;
            }

            // The idle grace counts from the end of a command: Load can take seconds (READ TOC, NOT READY retries),
            // and the Play posted right after it must still come before the CD-Text read. A failing command counts too.
            try
            {
                Handle(command);
            }
            finally
            {
                _lastCommand = _time.GetTimestamp();
            }
        }

        if (Interlocked.Exchange(ref _drained, 0) != 0)
        {
            EndOfPlan();
            return true;
        }

        if (TryStartOutput())
        {
            return true;
        }

        if (CanRead())
        {
            ReadChunk();
            return true;
        }

        if (CdTextDue(out var wait))
        {
            ReadCdTextOnce();
            return true;
        }

        Volatile.Write(ref _waitingForSpace, 1);
        if (!CanRead())
        {
            _wake.WaitOne(wait);
        }

        Volatile.Write(ref _waitingForSpace, 0);
        return true;
    }

    private void Handle(Command c)
    {
        if (c.HoldsOutput)
        {
            // Only this thread restarts the output (TryStartOutput), and not before this command is handled.
            lock (_outputLock)
            {
                _outputHolds--;
            }
        }

        if (c.Done is { } done)
        {
            try
            {
                switch (c.Kind)
                {
                    case CommandKind.Load:
                        Load();
                        break;
                    case CommandKind.Unload:
                        Unload(eject: false);
                        break;
                    case CommandKind.Eject:
                        Unload(eject: true);
                        break;
                }

                done.TrySetResult();
            }
#pragma warning disable CA1031 // handed to the awaiting caller
            catch (Exception ex)
#pragma warning restore CA1031
            {
                done.TrySetException(ex);
            }

            return;
        }

        var playable = _state is PlayerState.Stopped or PlayerState.Playing or PlayerState.Paused;
        switch (c.Kind)
        {
            case CommandKind.DeviceLost when _state == PlayerState.Playing:
                OutputLost();
                break;
            case CommandKind.Play when _state == PlayerState.Stopped:
                PlayFromStopped();
                break;
            case CommandKind.Play when _state == PlayerState.Paused:
                SetState(PlayerState.Playing);
                break;
            case CommandKind.Pause when _state == PlayerState.Playing:
                StopOutput();
                SetState(PlayerState.Paused);
                break;
            case CommandKind.Stop when playable:
                StopAtSelectedTrack();
                break;
            case CommandKind.PlayTrack when playable:
                PlayTrackFromStart((int)c.Arg);
                break;
            case CommandKind.Next when playable:
            case CommandKind.Previous when playable:
                Jump(c.Kind == CommandKind.Next);
                break;
            case CommandKind.Skip when playable:
                Seek(CurrentLba() + c.Arg, skip: true);
                break;
            case CommandKind.SeekTo when playable:
                Seek(c.Arg, skip: false);
                break;
            case CommandKind.StartScan when playable:
                BeginScan((PlayMode)c.Arg);
                break;
        }
    }

    private void Load()
    {
        StopOutput();
        _toc = null;
        _plan = null;
        _cdText = NoCdText;
        ForgetCdText();
        SetState(PlayerState.Loading);
        try
        {
            LoadDisc();
        }
        finally
        {
            // Whatever failed (opening the transport, ReadyWaiter giving up, a transport exception), never stay Loading.
            if (_state == PlayerState.Loading)
            {
                SetState(PlayerState.NoDisc);
            }
        }
    }

    private void LoadDisc()
    {
        if (_dev is null)
        {
            _transport = _open();
            _dev = new MmcDevice(_transport);
        }

        var options = _options;
        _ring = new PcmRing(BufferFrames(options)); // the output is stopped: the callback does not use the ring

        _reader = new CdAudioReader(_dev, c2: false, _time, StallTimeout, MaxNoSense,
                                    d => ReadToken().WaitHandle.WaitOne(d), "Playback");
        _chunkSectors = Math.Max(1, Math.Min(_reader.ChunkSectors, BufferFrames(options) / FramesPerSector));
        _chunkFrames = _chunkSectors * FramesPerSector;
        _startFrames = Math.Max(1, Math.Min(options.RefillFrames, BufferFrames(options) - _chunkFrames));
        _audio = new byte[_chunkSectors * AudioBytes];
        _unreadable = new bool[_chunkSectors];
        _speedSet = false;

        var toc = ReadToc(_dev);
        if (toc is null)
        {
            SetState(PlayerState.NoDisc);
            return;
        }

        _toc = toc;
        _audioTracks = toc.AudioTracks;
        if (_audioTracks.Count == 0)
        {
            SetState(PlayerState.NotAudio);
            return;
        }

        _mode = PlayMode.Normal;
        _selectedTrack = _audioTracks[0].Number;
        Reposition(null, _audioTracks[0].StartLba);
        _cdTextPending = true;
        SetState(PlayerState.Stopped);
    }

    // READ TOC format 0; null without a disc. Unit attention (a disc just inserted) and NOT READY are retried; any
    // other failure (a blank CD-R has no TOC) gives an empty TOC: not audio.
    private DiscToc? ReadToc(MmcDevice dev)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return DiscContentReader.ReadToc(dev);
            }
            catch (OpticalException ex) when (ex.Sense is { Key: 2, Asc: 0x3A })
            {
                return null;
            }
            catch (OpticalException ex) when (attempt < TocAttempts && ex.Sense is { Key: 6 } or { Key: 2, Asc: 0x04 })
            {
                if (ex.Sense is { Key: 2 }
                    && ReadyWaiter.Wait(dev, d => _cts.Token.WaitHandle.WaitOne(d), _cts.Token) == ReadyState.NoMedium)
                {
                    return null;
                }
            }
            catch (OpticalException)
            {
                return new DiscToc([], 0);
            }
        }
    }

    private void Unload(bool eject)
    {
        try
        {
            StopOutput();
            _ring.Clear();
            _toc = null;
            _plan = null;
            ForgetCdText();
            if (eject && _dev is null)
            {
                _transport = _open();
                _dev = new MmcDevice(_transport);
            }

            RestoreSpeed();
            if (eject)
            {
                try
                {
                    _dev!.StartStop(eject: true);
                }
                catch (OpticalException)
                {
                    // The drive refused (e.g. removal prevented by another app); the player is unloaded anyway.
                }
            }
        }
        finally
        {
            try
            {
                CloseDevice();
            }
            finally
            {
                SetState(PlayerState.NoDisc); // even when opening, restoring the speed or ejecting threw
            }
        }
    }

    private void CloseDevice()
    {
        _reader = null;
        _dev = null;
        _transport?.Dispose();
        _transport = null;
    }

    private void RestoreSpeed()
    {
        try
        {
            _dev?.SetCdSpeed(MaxSpeed, MaxSpeed);
        }
        catch (OpticalException)
        {
            // Best effort: the drive may not support SET CD SPEED or the disc is gone.
        }

        _speedSet = false;
    }

    private void LowerSpeed()
    {
        if (_speedSet || _dev is null)
        {
            return;
        }

        _speedSet = true;
        try
        {
            _dev.SetCdSpeed(_options.ReadKBps, MaxSpeed);
        }
        catch (OpticalException)
        {
            // Rejected: play at whatever speed the drive picks.
        }
    }

    // The CD-Text is read only while stopped or paused and after CdTextIdleGrace without commands: READ TOC format 5
    // takes ~8 s on the GU90N and the ring cannot cover that while playing. `wait` is how long the reader may sleep.
    private bool CdTextDue(out TimeSpan wait)
    {
        wait = IdleWait;
        if (!_cdTextPending || _dev is null || _state is not (PlayerState.Stopped or PlayerState.Paused))
        {
            return false;
        }

        var left = CdTextIdleGrace - _time.GetElapsedTime(_lastCommand);
        if (left <= TimeSpan.Zero)
        {
            return true;
        }

        if (left < wait)
        {
            wait = left;
        }

        return false;
    }

    // One READ TOC format 5, merged into the packs kept from the reads before. It is not cancelled: a command posted
    // meanwhile waits for it (one SCSI command cannot be aborted anyway) and is handled before the next read, so no
    // completed read is ever thrown away. The CD-Text is published once a read adds nothing, fails, or after
    // CdTextReads reads.
    private void ReadCdTextOnce()
    {
        var merger = _cdTextMerger ??= new CdTextPackMerger();
        bool more;
        try
        {
            more = DiscContentReader.ReadCdTextOnce(_dev!, merger);
        }
        catch (Exception ex) when (ex is not (MediumLostException or OperationCanceledException))
        {
            more = false; // a transport failure: keep what was merged rather than retry forever
        }

        if (more && ++_cdTextReadsDone < CdTextReads)
        {
            return;
        }

        _cdText = merger.ValidSequences.Count == 0 ? NoCdText : merger.Decode();
        ForgetCdText();
        CdTextLoaded?.Invoke(this, EventArgs.Empty);
    }

    private void ForgetCdText()
    {
        _cdTextPending = false;
        _cdTextMerger = null;
        _cdTextReadsDone = 0;
    }

    // The output device went away and miniaudio did not reroute it. The output is restarted at once by TryStartOutput
    // (Start reopens the current default device; the ring is still full); only a failing restart, or a second loss
    // right after one, pauses with NoOutput.
    private void OutputLost()
    {
        StopOutput();
        var now = _time.GetTimestamp();
        if (_lastOutputLoss != 0 && _time.GetElapsedTime(_lastOutputLoss, now) < OutputLossWindow)
        {
            _lastOutputLoss = 0;
            SetState(PlayerState.Paused);
            Alert?.Invoke(this, PlayerAlert.NoOutput);
            return;
        }

        _lastOutputLoss = now;
    }

    // Publishes the token source of the read about to start; null when a command is already waiting (the read is
    // skipped and the command handled first). Post cancels the published source.
    private CancellationTokenSource? BeginRead()
    {
        var read = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        Interlocked.Exchange(ref _readCts, read); // full fence: Post either sees this source or we see its command
        if (_commands.Reader.TryPeek(out _))
        {
            EndRead();
            return null;
        }

        return read;
    }

    private void EndRead() => Interlocked.Exchange(ref _readCts, null)?.Dispose();

    // A read cancelled by a posted command (not by Dispose): abandon it and handle the command.
    private bool Abandoned(CancellationTokenSource read) =>
        read.IsCancellationRequested && !_cts.IsCancellationRequested;

    // Token of the read in progress (the reader's delays wait on it), else the player's.
    private CancellationToken ReadToken() => Volatile.Read(ref _readCts)?.Token ?? _cts.Token;

    private bool CanRead()
    {
        if (_state is not (PlayerState.Playing or PlayerState.Paused) || _plan is null || _reader is null
            || Volatile.Read(ref _endOfData) != 0)
        {
            return false;
        }

        return _ring.FreeFrames >= SectorsToRead() * FramesPerSector;
    }

    private int SectorsToRead() => (int)Math.Min(_chunkSectors, _plan!.Segments[_segment].EndLba - _readLba);

    private void ReadChunk()
    {
        var segment = _plan!.Segments[_segment];
        var n = SectorsToRead();
        if (BeginRead() is not { } read)
        {
            return;
        }

        try
        {
            BeforeRead?.Invoke(_readLba);
            Volatile.Write(ref _readStarted, _time.GetTimestamp());
            Volatile.Write(ref _readInFlight, 1);
            _reader!.Read(_readLba, n, wantC2: false, _audio, default, _unreadable, read.Token);
        }
        catch (OperationCanceledException) when (Abandoned(read))
        {
            return; // nothing written: the ring, the map and _readLba are unchanged, so this chunk is read again
        }
        finally
        {
            Volatile.Write(ref _readInFlight, 0);
            EndRead();
        }

        var samples = MemoryMarshal.Cast<byte, short>(_audio.AsSpan(0, n * AudioBytes));
        if (!BitConverter.IsLittleEndian)
        {
            BinaryPrimitives.ReverseEndianness(samples, samples); // CD-DA samples are little-endian
        }

        if (_readLba != _nextMapLba)
        {
            _map.Add(_writtenFrames, _readLba); // a jump between segments: the frames written next are this LBA
        }

        _writtenFrames += _ring.Write(samples);
        _readLba += n;
        _nextMapLba = _readLba;
        if (_readLba >= segment.EndLba)
        {
            if (++_segment < _plan.Segments.Count)
            {
                _readLba = _plan.Segments[_segment].StartLba;
            }
            else
            {
                Volatile.Write(ref _endOfData, 1);
            }
        }

        if (_unreadable.AsSpan(0, n).Contains(true))
        {
            Alert?.Invoke(this, PlayerAlert.ReadError); // the reader zeroed them: silence
        }
    }
}
