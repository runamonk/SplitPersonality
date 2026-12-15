namespace SplitPersonality.Core;

// What to do when the target already exists.
public enum ConflictMode { Ask, Overwrite, Skip, KeepBoth, OverwriteOlder }
public enum ConflictChoice { Overwrite, Skip, KeepBoth, Cancel }

public sealed record ConflictInfo(string Target, string SourceName, long? SourceSize, DateTime? SourceModified, long? TargetSize, DateTime? TargetModified);
public sealed record ConflictAnswer(ConflictChoice Choice, bool ForAll = false);

// What to do about an item that can't be done right now, such as a file another program has open.
public enum TroubleChoice { Retry, Skip, Cancel }
public sealed record TroubleAnswer(TroubleChoice Choice, bool ForAll = false);

// Files and bytes so far. Total is 0 while it is still unknown.
// Copied counts only bytes that were really read and written, not skips or same-drive moves, so a speed can come from it.
public sealed record OperationProgress(string Current, int FilesDone, int FilesTotal, long BytesDone, long BytesTotal, long Copied = 0);

// Carries one copy, move, extract or archive job: its progress, its cancel button and its conflict answers.
// Ask is called on the worker thread and may block while the person decides.
public sealed class Operation(ConflictMode mode = ConflictMode.Ask, Func<ConflictInfo, ConflictAnswer>? ask = null,
    IProgress<OperationProgress>? progress = null, CancellationToken token = default)
{
    private ConflictMode _mode = mode;
    private long _bytesDone, _copied, _lastReport;
    private int _filesDone;
    private string _current = "";

    public CancellationToken Token { get; } = token;
    public int FilesTotal { get; set; }
    public long BytesTotal { get; set; }
    public int FilesDone => _filesDone;
    // Files left alone because the person chose Skip.
    public int Skipped { get; private set; }
    // Asked about an item that fails (its name, why), on the worker thread. Without it a failure stops the job.
    public Func<string, string, TroubleAnswer>? AskTrouble { get; init; }
    private bool _skipTrouble;

    // Does one item; when it fails, asks whether to try again, skip it (or every one that fails from now on) or stop.
    // False when it was skipped.
    public bool Try(string name, Action action)
    {
        while (true)
        {
            // What a failed attempt had counted is taken back, so a retry or skip doesn't count it twice.
            var (bytes, copied) = (_bytesDone, _copied);
            try
            {
                action();
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && AskTrouble != null)
            {
                (_bytesDone, _copied) = (bytes, copied);
                var answer = _skipTrouble ? new TroubleAnswer(TroubleChoice.Skip) : AskTrouble!(name, e.Message);
                if (answer.Choice == TroubleChoice.Cancel) throw new OperationCanceledException(Token);
                if (answer.Choice == TroubleChoice.Retry) continue;
                if (answer.ForAll) _skipTrouble = true;
                Skipped++;
                return false;
            }
        }
    }

    // A copy or move found links among its sources, which another copy engine might follow. Also true when it
    // stopped, or found folders it couldn't look into, before it could tell: false only when it looked through everything.
    public bool HasLinks { get; internal set; }

    // Null means leave this one alone; otherwise the path to write to, which may be a new free name.
    // Exists says what is taken when the target isn't on disk, such as a name inside an archive.
    public string? Decide(ConflictInfo conflict, Func<string, bool>? exists = null)
    {
        var choice = _mode switch
        {
            ConflictMode.Overwrite => ConflictChoice.Overwrite,
            ConflictMode.Skip => ConflictChoice.Skip,
            ConflictMode.KeepBoth => ConflictChoice.KeepBoth,
            ConflictMode.OverwriteOlder => conflict.SourceModified is { } source && conflict.TargetModified is { } target && source > target
                ? ConflictChoice.Overwrite : ConflictChoice.Skip,
            _ => AskNow(conflict)
        };
        switch (choice)
        {
            case ConflictChoice.Cancel: throw new OperationCanceledException(Token);
            case ConflictChoice.Skip: Skipped++; return null;
            case ConflictChoice.KeepBoth: return PathRules.FreeName(Path.GetDirectoryName(conflict.Target)!, Path.GetFileName(conflict.Target), exists);
            default: return conflict.Target;
        }
    }

    private ConflictChoice AskNow(ConflictInfo conflict)
    {
        if (ask == null) return ConflictChoice.Skip;
        var answer = ask(conflict);
        if (answer.ForAll && answer.Choice != ConflictChoice.Cancel)
            _mode = answer.Choice switch { ConflictChoice.Overwrite => ConflictMode.Overwrite, ConflictChoice.KeepBoth => ConflictMode.KeepBoth, _ => ConflictMode.Skip };
        return answer.Choice;
    }

    // Pause holds any job at the next thing it reports (a file starting, a piece of one, a file done); Cancel still gets through.
    private readonly ManualResetEventSlim _running = new(true);
    public bool IsPaused => !_running.IsSet;
    public void Pause() => _running.Reset();
    public void Resume() => _running.Set();
    public void WaitWhilePaused() => _running.Wait(Token);

    public void Starting(string name)
    {
        WaitWhilePaused();
        _current = name;
        Report(force: true);
    }

    public void Bytes(long count, bool copied = false)
    {
        WaitWhilePaused();
        _bytesDone += count;
        if (copied) _copied += count;
        Report();
    }

    public void FileDone()
    {
        WaitWhilePaused();
        _filesDone++;
        Report(force: true);
    }

    // Twenty reports a second at most, so a fast copy of small files doesn't flood the window.
    private void Report(bool force = false)
    {
        if (progress == null) return;
        var now = Environment.TickCount64;
        if (!force && now - _lastReport < 50) return;
        _lastReport = now;
        progress.Report(new OperationProgress(_current, _filesDone, FilesTotal, _bytesDone, BytesTotal, _copied));
    }

    // Copies a stream in pieces so progress moves and Cancel works inside a big file.
    public void Pump(Stream from, Stream to)
    {
        var buffer = new byte[1 << 20];
        int read;
        while ((read = from.Read(buffer, 0, buffer.Length)) > 0)
        {
            WaitWhilePaused();
            Token.ThrowIfCancellationRequested();
            to.Write(buffer, 0, read);
            Bytes(read, copied: true);
        }
    }
}
