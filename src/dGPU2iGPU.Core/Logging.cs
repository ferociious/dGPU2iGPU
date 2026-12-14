namespace dGPU2iGPU.Core;

/// <summary>Minimal log sink used by the switch engine and backends.</summary>
public interface ISwitchLog
{
    void Info(string message);
    void Warn(string message);
    void Error(string message, Exception? exception = null);
}

/// <summary>Discards everything. Default when no logger is supplied.</summary>
public sealed class NullSwitchLog : ISwitchLog
{
    public static NullSwitchLog Instance { get; } = new();

    public void Info(string message) { }
    public void Warn(string message) { }
    public void Error(string message, Exception? exception = null) { }
}

/// <summary>
/// Appends timestamped lines to a log file. Best-effort: a failed log write never
/// breaks a GPU switch.
/// </summary>
public sealed class FileSwitchLog : ISwitchLog
{
    private readonly string _path;
    private readonly object _gate = new();

    public FileSwitchLog(string path)
    {
        _path = path;
    }

    public void Info(string message) => Write("INFO", message, null);

    public void Warn(string message) => Write("WARN", message, null);

    public void Error(string message, Exception? exception = null) => Write("ERROR", message, exception);

    private void Write(string level, string message, Exception? exception)
    {
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}";
        if (exception is not null)
        {
            line += $" ({exception.GetType().Name}: {exception.Message})";
        }

        try
        {
            lock (_gate)
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.AppendAllText(_path, line + Environment.NewLine);
            }
        }
        catch
        {
            // Logging is diagnostics only; never let it fail a switch.
        }
    }
}

/// <summary>Keeps lines in memory. Used by tests and dry runs.</summary>
public sealed class MemorySwitchLog : ISwitchLog
{
    private readonly List<string> _lines = new();
    private readonly object _gate = new();

    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_gate)
            {
                return _lines.ToArray();
            }
        }
    }

    public void Info(string message) => Add("INFO", message, null);

    public void Warn(string message) => Add("WARN", message, null);

    public void Error(string message, Exception? exception = null) => Add("ERROR", message, exception);

    private void Add(string level, string message, Exception? exception)
    {
        var line = exception is null
            ? $"[{level}] {message}"
            : $"[{level}] {message} ({exception.GetType().Name}: {exception.Message})";
        lock (_gate)
        {
            _lines.Add(line);
        }
    }
}

/// <summary>Writes to several sinks at once (for example console plus file).</summary>
public sealed class CompositeSwitchLog : ISwitchLog
{
    private readonly ISwitchLog[] _sinks;

    public CompositeSwitchLog(params ISwitchLog[] sinks)
    {
        _sinks = sinks;
    }

    public void Info(string message)
    {
        foreach (var sink in _sinks) sink.Info(message);
    }

    public void Warn(string message)
    {
        foreach (var sink in _sinks) sink.Warn(message);
    }

    public void Error(string message, Exception? exception = null)
    {
        foreach (var sink in _sinks) sink.Error(message, exception);
    }
}
