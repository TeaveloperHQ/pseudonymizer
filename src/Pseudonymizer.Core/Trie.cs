namespace Pseudonymizer.Core;

/// <summary>명단 전체를 글 한 번 훑어 찾는다. 명단이 커져도 느려지지 않는다.</summary>
internal sealed class Trie
{
    private sealed class Node { public Dictionary<char, Node>? Next; public Known? Known; public string? Owner; public bool Strict; public bool Given; }
    private readonly Node _root = new();
    private readonly bool[] _first = new bool[65536];

    public void Add(Known k, string owner, bool strict, bool given = false)
    {
        var n = _root;
        foreach (var c in k.Value.Where(c => !Gap(c)).Select(Fold))
        {
            n.Next ??= new();
            if (!n.Next.TryGetValue(c, out var x)) n.Next[c] = x = new Node();
            n = x;
        }
        if (n == _root || n.Known != null) return;
        n.Known = k; n.Owner = owner; n.Strict = strict; n.Given = given;
        _first[Fold(k.Value.First(c => !Gap(c)))] = true;
    }

    // 영문은 대소문자를 가리지 않는다(메일 주소·영문 이름).
    private static char Fold(char c) => c is >= 'A' and <= 'Z' ? (char)(c + 32) : c;
    private static bool Gap(char c) => c is ' ' or '\t' or ' ' or '　';
    private static bool Hangul(char c) => c is >= '가' and <= '힣';

    public void Find(string s, List<Hit> hits)
    {
        for (var i = 0; i < s.Length; i++)
        {
            if (!_first[Fold(s[i])]) continue;
            var n = _root;
            Node? best = null;
            var bestEnd = 0;
            var gaps = 0;
            var spaced = false;
            for (var j = i; j < s.Length; j++)
            {
                if (n != _root && Gap(s[j]) && gaps < 3) { gaps++; spaced = true; continue; }
                if (n.Next == null || !n.Next.TryGetValue(Fold(s[j]), out var x)) break;
                n = x; gaps = 0;
                if (n.Known != null && !(n.Given && spaced) && Fits(s, i, j + 1, n)) { best = n; bestEnd = j + 1; }
            }
            if (best == null) continue;
            hits.Add(new Hit(i, bestEnd - i, best.Known!.Category, best.Known.Value, best.Owner, best.Known.Value.Length == 4 && best.Known.Category == "학번"));
            i = bestEnd - 1;
        }
    }

    private static bool Fits(string s, int start, int end, Node n)
    {
        var v = n.Known!.Value;
        var before = start > 0 ? s[start - 1] : ' ';
        var after = end < s.Length ? s[end] : ' ';
        if (char.IsAsciiDigit(v[0]) && Quantity(s, start, end)) return false;
        if (!Hangul(v[0]) || !Hangul(v[^1]))
            return !(char.IsAsciiLetterOrDigit(v[0]) && Same(v[0], before)) && !(char.IsAsciiLetterOrDigit(v[^1]) && Same(v[^1], after));
        if (n.Strict) return !Hangul(before) && Detector.PersonSuffix(s, end);
        if (v.Length >= 3) return true;
        return !Hangul(before) && Detector.Particle(s, end);
    }

    private static readonly string[] Units = { "원", "명", "개", "건", "점", "회", "%", "년", "km", "kg", "MB", "KB", "GB", "ms", "px" };

    // '30105원', '30105.7', '1,30105' 은 학번이 아니라 수량이다.
    private static bool Quantity(string s, int start, int end)
    {
        if (end + 1 < s.Length && s[end] == '.' && char.IsAsciiDigit(s[end + 1])) return true;
        if (start > 1 && s[start - 1] == '.' && char.IsAsciiDigit(s[start - 2])) return true;
        foreach (var u in Units) if (string.CompareOrdinal(s, end, u, 0, u.Length) == 0) return true;
        return false;
    }

    // 숫자 옆의 숫자, 글자 옆의 글자일 때만 '이어진 말'로 본다.
    private static bool Same(char a, char b) => char.IsDigit(a) ? char.IsDigit(b) : char.IsAsciiLetter(b);
}
