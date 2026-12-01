namespace Pseudonymizer.Gateway;

public sealed record Sent(DateTime Time, string Text, int Masked);

/// <summary>실제로 나간 가명 글. 막거나 묻지 않는다. 메모리에만 최근 것을 둔다.</summary>
public sealed class History
{
    private readonly LinkedList<Sent> _sent = new();
    public IReadOnlyList<Sent> Items { get { lock (_sent) return _sent.ToList(); } }

    public void Record(string text, int masked)
    {
        lock (_sent)
        {
            if (_sent.First?.Value.Text == text) return;
            _sent.AddFirst(new Sent(DateTime.Now, text.Length > 20_000 ? text[..20_000] + "\n…(줄임)" : text, masked));
            while (_sent.Count > 30) _sent.RemoveLast();
        }
    }
}
