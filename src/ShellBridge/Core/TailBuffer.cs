using System.Text;

namespace ShellBridge.Core;

/// <summary>Keeps only the last <c>cap</c> characters of a stream while counting everything seen.</summary>
public sealed class TailBuffer(int cap)
{
    private readonly StringBuilder _sb = new();
    private readonly object _lock = new();
    public long TotalChars { get; private set; }

    public void Append(ReadOnlySpan<char> chunk)
    {
        lock (_lock)
        {
            TotalChars += chunk.Length;
            _sb.Append(chunk);
            if (_sb.Length > cap * 2) _sb.Remove(0, _sb.Length - cap);
        }
    }

    /// <summary>Characters currently retained (at most <c>cap</c> are ever reported).</summary>
    public int Retained { get { lock (_lock) return Math.Min(_sb.Length, cap); } }

    /// <summary>Snapshot of the last <paramref name="limit"/> characters (default: the buffer's own cap).</summary>
    public CappedText Snapshot(int? limit = null)
    {
        lock (_lock)
        {
            var start = Math.Max(0, _sb.Length - Math.Min(limit ?? cap, cap));
            if (start < _sb.Length && char.IsLowSurrogate(_sb[start])) start++;
            var tail = _sb.ToString(start, _sb.Length - start);
            return TextCap.Finish(tail, TotalChars);
        }
    }
}

public readonly record struct CappedText(string Text, bool Truncated, long TotalChars);

public static class TextCap
{
    /// <summary>
    /// Splits one total budget between two streams: a stream that fits in half the budget keeps all of it and
    /// the other gets the remainder; otherwise each gets half.
    /// </summary>
    public static (int First, int Second) SplitBudget(int firstLen, int secondLen, int total)
    {
        if (firstLen + secondLen <= total) return (firstLen, secondLen);
        var half = total / 2;
        if (firstLen <= half) return (firstLen, total - firstLen);
        if (secondLen <= half) return (total - secondLen, secondLen);
        return (half, total - half);
    }

    public static CappedText Finish(string tail, long total)
    {
        if (total <= tail.Length) return new CappedText(tail, false, total);
        var marker = $"[ShellBridge: output truncated, showing the last {tail.Length} of {total} characters]\n";
        return new CappedText(marker + tail, true, total);
    }

    /// <summary>Caps an in-memory string to its last <paramref name="cap"/> characters.</summary>
    public static CappedText Cap(string text, int cap)
    {
        if (text.Length <= cap) return new CappedText(text, false, text.Length);
        var start = text.Length - cap;
        if (char.IsLowSurrogate(text[start])) start++;
        return Finish(text[start..], text.Length);
    }
}
