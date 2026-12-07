
namespace MusicBurner.Optical.Play;

// Transport commands of CdPlayer (run on the reader thread): repositioning, next/previous, seek, scans, end of plan.
public sealed partial class CdPlayer
{
    // Stops the output, empties the ring and makes the next frame heard be `lba` of `plan` (null: nothing to read).
    private void Reposition(PlaybackPlan? plan, long lba)
    {
        StopOutput();
        _ring.Clear();
        Volatile.Write(ref _endOfData, 0);
        Volatile.Write(ref _drained, 0);
        Volatile.Write(ref _starved, 0);
        _plan = plan;
        if (plan is not null)
        {
            _segment = 0;
            while (_segment < plan.Segments.Count && plan.Segments[_segment].EndLba <= lba)
            {
                _segment++;
            }

            if (_segment < plan.Segments.Count)
            {
                lba = Math.Max(lba, plan.Segments[_segment].StartLba);
            }
            else
            {
                Volatile.Write(ref _endOfData, 1);
            }
        }

        _readLba = lba;
        _nextMapLba = lba;
        _writtenFrames = _ring.TotalReadFrames;
        _map.Reset(_writtenFrames, lba);
    }

    private long CurrentLba() => _map.LbaHeard(_ring.TotalReadFrames);

    private int TrackAt(long lba) => PlaybackPlan.Locate(_toc!, lba).Track;

    private long StartOf(int track)
    {
        foreach (var t in _audioTracks)
        {
            if (t.Number >= track)
            {
                return t.StartLba;
            }
        }

        return _audioTracks[0].StartLba;
    }

    private PlaybackPlan BuildPlan(PlayMode mode, int fromTrack)
    {
        var toc = _toc!;
        var o = _options;
        return mode switch
        {
            PlayMode.IntroScan => PlaybackPlan.IntroScan(toc, fromTrack, Math.Max(1, o.IntroSeconds)),
            PlayMode.AcrossChanges => PlaybackPlan.AcrossChanges(toc, fromTrack, Math.Max(1, o.AcrossSeconds)),
            _ => PlaybackPlan.Normal(toc, fromTrack),
        };
    }

    private void StartPlaying(PlaybackPlan plan, long lba)
    {
        Reposition(plan, lba);
        LowerSpeed();
        SetState(PlayerState.Playing);
    }

    private void PlayFromStopped()
    {
        var plan = BuildPlan(_mode, _selectedTrack);
        if (plan.Segments.Count == 0)
        {
            return;
        }

        // Stopped after a seek: Normal play starts there; a scan starts at its first segment.
        var lba = CurrentLba();
        StartPlaying(plan, plan.SegmentAt(lba) >= 0 && plan.Mode == PlayMode.Normal ? lba : plan.Segments[0].StartLba);
    }

    private void PlayTrackFromStart(int track)
    {
        if (!_audioTracks.Any(t => t.Number == track))
        {
            return;
        }

        var plan = PlaybackPlan.Normal(_toc!, track);
        _mode = PlayMode.Normal;
        _selectedTrack = track;
        StartPlaying(plan, plan.Segments[0].StartLba);
        RaiseStateChanged();
    }

    private void BeginScan(PlayMode mode)
    {
        var current = TrackAt(CurrentLba());
        var plan = BuildPlan(mode, current > 0 ? current : _selectedTrack);
        if (plan.Segments.Count == 0)
        {
            return;
        }

        _mode = mode;
        StartPlaying(plan, plan.Segments[0].StartLba);
        RaiseStateChanged();
    }

    private void StopAtSelectedTrack()
    {
        var current = TrackAt(CurrentLba());
        if (current > 0)
        {
            _selectedTrack = current;
        }

        _mode = PlayMode.Normal; // Stop also ends a scan
        Reposition(null, StartOf(_selectedTrack));
        SetState(PlayerState.Stopped);
        RaiseStateChanged();
    }

    // Next/previous: tracks in Normal (the plan is rebuilt from the target track), segments in a scan. Stopped, it
    // only moves the selection.
    private void Jump(bool next)
    {
        var lba = CurrentLba();
        if (_state == PlayerState.Stopped || _plan is null)
        {
            var all = PlaybackPlan.Normal(_toc!, 0);
            var to = next ? all.NextStart(lba) : all.PreviousStart(lba);
            if (to >= 0)
            {
                _selectedTrack = TrackAt(to);
                Reposition(null, to);
                RaiseStateChanged();
            }

            return;
        }

        var plan = _plan;
        var target = next ? plan.NextStart(lba) : plan.PreviousStart(lba);
        if (target < 0)
        {
            return;
        }

        if (plan.Mode == PlayMode.Normal)
        {
            plan = PlaybackPlan.Normal(_toc!, TrackAt(target));
        }

        Reposition(plan, target);
    }

    // Skip stays inside the current scan segment; a seek outside the scan's segments returns to Normal play.
    private void Seek(long lba, bool skip)
    {
        lba = Math.Clamp(lba, _audioTracks[0].StartLba, _audioTracks[^1].EndLba - 1);
        if (_state == PlayerState.Stopped || _plan is null)
        {
            if (TrackAt(lba) is var stopped and > 0)
            {
                _selectedTrack = stopped;
                Reposition(null, lba);
                RaiseStateChanged();
            }

            return;
        }

        var plan = _plan;
        if (plan.Mode != PlayMode.Normal)
        {
            var current = plan.SegmentAt(CurrentLba());
            if (skip && current >= 0)
            {
                var s = plan.Segments[current];
                Reposition(plan, Math.Clamp(lba, s.StartLba, s.EndLba - 1));
                return;
            }

            if (plan.SegmentAt(lba) >= 0)
            {
                Reposition(plan, lba);
                return;
            }

            _mode = PlayMode.Normal;
            RaiseStateChanged();
        }

        if (TrackAt(lba) is var track and > 0)
        {
            Reposition(PlaybackPlan.Normal(_toc!, track), lba);
        }
    }

    // The ring ran out after the last segment: stop; Normal selects the first track, a scan returns to Normal.
    private void EndOfPlan()
    {
        if (_state != PlayerState.Playing)
        {
            return;
        }

        if (_mode == PlayMode.Normal)
        {
            _selectedTrack = _audioTracks[0].Number;
        }

        _mode = PlayMode.Normal;
        Reposition(null, StartOf(_selectedTrack));
        SetState(PlayerState.Stopped);
        RaiseStateChanged();
    }

    private void DiscLost()
    {
        StopOutput();
        _ring.Clear();
        _toc = null;
        _plan = null;
        ForgetCdText();
        Volatile.Write(ref _endOfData, 0);
        SetState(PlayerState.NoDisc);
        Alert?.Invoke(this, PlayerAlert.DiscLost);
    }

    // A read that cannot go on (stalled drive, transport failure): stop on the selected track and report it.
    private void PlaybackFailed()
    {
        StopOutput();
        if (_toc is null || _audioTracks.Count == 0)
        {
            return;
        }

        Reposition(null, StartOf(_selectedTrack));
        SetState(PlayerState.Stopped);
        Alert?.Invoke(this, PlayerAlert.ReadError);
    }

    private void SetState(PlayerState state)
    {
        if (_state != state)
        {
            _state = state;
            RaiseStateChanged();
        }
    }

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    private sealed record Command(CommandKind Kind, long Arg = 0, TaskCompletionSource? Done = null,
                                  bool HoldsOutput = false);
}
