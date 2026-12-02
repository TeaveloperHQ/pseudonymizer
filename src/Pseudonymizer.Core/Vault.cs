using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Pseudonymizer.Core;

/// <summary>명단 — 가려야 할 값. 번호는 없다.</summary>
public sealed record Known(string Category, string Value);

/// <summary>어느 작업에서 어떤 값에 어떤 가명을 주었는지.</summary>
public sealed record Entry(string Category, string Value, int Number, string Task)
{
    // 대괄호가 있어야 '학생1'과 '학생12', '학생1명'이 섞이지 않는다.
    // 학번은 개인을 가리키는 번호만 바꾸고 학년·반은 남긴다 — AI가 반별로 묶을 수 있어야 한다.
    public string Token => Category == "학번" && Seat.Match(Value) is { Success: true } m
        ? $"[학번{m.Groups[1].Value}학년{m.Groups[2].Value}반-{Number}]" : $"[{Category}{Number}]";

    private static readonly Regex Seat = new(@"^([1-6])(0[1-9]|[12]\d|30)(?:0[1-9]|[1-4]\d)$", RegexOptions.Compiled);
}

public sealed class VaultState
{
    public List<Known> Known { get; set; } = new();
    public List<Entry> Entries { get; set; } = new();
    /// <summary>한 번 쓴 번호는 비운 뒤에도 다시 쓰지 않는다. 옛 문서가 다른 사람으로 복원되지 않게 한다.</summary>
    public Dictionary<string, HashSet<int>> Used { get; set; } = new();
    /// <summary>교사가 사람이 아니라고 뺀 말. 자동으로 다시 등록하지 않는다.</summary>
    public HashSet<string> Ignored { get; set; } = new();
    /// <summary>교사가 확인한 사본(또는 AI가 쓴 결과)의 SHA-256. 이 목록에 없는 파일은 AI에게 주지 않는다.</summary>
    public HashSet<string> Approved { get; set; } = new();
    /// <summary>사본·빠른 가명의 작업. 날이 바뀌거나 '새 작업'을 누르면 바뀐다.</summary>
    public string ManualTask { get; set; } = "";
    public string ManualDay { get; set; } = "";
    public string Epoch { get; set; } = Guid.NewGuid().ToString("N");

    private Dictionary<string, Known>? _known;
    private Dictionary<(string, string), Entry>? _entries;

    public Known Register(string category, string value)
    {
        value = value.Trim();
        if (value.Length == 0) throw new ArgumentException("빈 값은 가명으로 바꿀 수 없습니다.");
        _known ??= Known.ToDictionary(k => k.Value);
        if (_known.TryGetValue(value, out var found)) return found;
        var k = new Known(category, value);
        Known.Add(k);
        return _known[value] = k;
    }

    /// <summary>
    /// 작업 안에서는 같은 값에 같은 가명, 작업이 다르면 다른 가명.
    /// 번호는 무작위 — 명단 순서(출석번호)도, 여러 작업을 잇는 고리도 남기지 않는다.
    /// </summary>
    public Entry Issue(string category, string value, string task)
    {
        value = value.Trim();
        _known ??= Known.ToDictionary(k => k.Value);
        if (category != "표기" && _known.TryGetValue(value, out var k)) category = k.Category;
        _entries ??= Entries.ToDictionary(e => (e.Task, e.Value));
        if (_entries.TryGetValue((task, value), out var found)) return found;
        if (!Used.TryGetValue(category, out var used)) Used[category] = used = new();
        var top = 1000;
        while (used.Count * 2 > top - top / 10) top *= 10;
        int n;
        do n = RandomNumberGenerator.GetInt32(top / 10, top); while (!used.Add(n));
        var entry = new Entry(category, value, n, task);
        Entries.Add(entry);
        return _entries[(task, value)] = entry;
    }

    /// <summary>찾은 것에 줄 가명. 성 없이 부른 이름은 그 사람의 번호에 '-이름' 을 붙여 같은 사람임을 남긴다.</summary>
    public string Token(Hit h, string task)
    {
        if (h.Owner == null) return Issue(h.Category, h.Value, task).Token;
        var t = Issue(h.Category, h.Owner, task).Token[1..^1];
        return h.Category != "학번" ? $"[{t}-이름]" : h.Value[0] == '0' ? $"[{t}-번호2]" : $"[{t}-번호]";
    }

    /// <summary>가명 → 실제 값. 모르는 가명이면 null.</summary>
    public static string? Lookup(Func<string, string?> map, string token)
    {
        string? Base(string suffix) => token.EndsWith(suffix + "]", StringComparison.Ordinal) ? map(token[..^(suffix.Length + 1)] + "]") : null;
        if (Base("-이름") is { } full) return full.Length == 3 ? full[1..] : full;
        if (Base("-번호2") is { Length: 5 } two) return two[3..];
        if (Base("-번호") is { Length: 5 } one) return one[3..].TrimStart('0');
        return map(token);
    }

    /// <summary>명단에서 뺀다. 이미 준 가명은 되돌릴 수 있게 남긴다.</summary>
    public bool Remove(string value)
    {
        value = value.Trim();
        var n = Known.RemoveAll(k => k.Value == value);
        if (n == 0) return false;
        Ignored.Add(value);
        _known = null;
        Epoch = Guid.NewGuid().ToString("N");
        return true;
    }

    /// <summary>교사가 직접 넣을 때. 뺐던 말도 다시 넣는다.</summary>
    public void Add(string category, string value)
    {
        Ignored.Remove(value.Trim());
        // '기타'로 넣은 전화번호는 자동으로 찾은 전화번호와 같은 가명을 써야 같은 번호임이 남는다.
        if (category == "기타" && Detector.IsPhone(value.Trim())) category = "전화";
        Register(category, value);
    }

    public string Manual()
    {
        var today = DateTime.Now.ToString("yyyyMMdd");
        if (ManualTask == "" || ManualDay != today) NewManual();
        return ManualTask;
    }

    public void NewManual() { ManualTask = "manual-" + Guid.NewGuid().ToString("N"); ManualDay = DateTime.Now.ToString("yyyyMMdd"); }
    public void Clear() { Known.Clear(); Entries.Clear(); Approved.Clear(); _known = null; _entries = null; Epoch = Guid.NewGuid().ToString("N"); }
}

/// <summary>
/// 가명 대응표. 교사 PC 에만, 암호화해서 둔다(Windows DPAPI — 그 Windows 계정으로만 열린다).
/// GUI·MCP·훅이 서로 다른 프로세스라 파일 잠금으로 직렬화한다.
/// </summary>
public sealed class Vault
{
    public const string DirVariable = "TEAVELOPER_PSEUDONYMIZER_DATA";
    public static readonly Regex TokenRe = new(@"\[(?:학생|교사|교직원|학부모|외부인|기타|이름|학번|전화|주소|표기)(?:\d학년\d{1,2}반-)?\d+(?:-이름|-번호2?)?\]", RegexOptions.Compiled);

    public string Dir { get; }
    private string FilePath => Path.Combine(Dir, "mapping.vault");

    public Vault(string? dir = null)
    {
        Dir = dir ?? DefaultDir();
        Directory.CreateDirectory(Dir);
    }

    public static string DefaultDir()
    {
        var custom = Environment.GetEnvironmentVariable(DirVariable);
        return !string.IsNullOrWhiteSpace(custom) ? custom : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
            "Teaveloper", "Pseudonymizer");
    }

    public VaultState Read() { using var _ = Lock(); return Load(); }

    public T Update<T>(Func<VaultState, T> change)
    {
        using var _ = Lock();
        var state = Load();
        var result = change(state);
        Save(state);
        return result;
    }

    private VaultState? _hot;
    private (DateTime, long) _stamp;

    /// <summary>
    /// 관문 전용. 파일이 그대로면 다시 읽지 않고, 새로 생긴 것이 있을 때만 쓴다.
    /// 돌려받은 상태를 밖에 내보내지 않는다.
    /// </summary>
    public T Fast<T>(Func<VaultState, T> use)
    {
        using var _ = Lock();
        var stamp = Stamp();
        if (_hot == null || stamp != _stamp) { _hot = Load(); _stamp = stamp; }
        var (known, entries) = (_hot.Known.Count, _hot.Entries.Count);
        try
        {
            var result = use(_hot);
            if (_hot.Known.Count != known || _hot.Entries.Count != entries) { Save(_hot); _stamp = Stamp(); }
            return result;
        }
        catch { _hot = null; throw; }
    }

    private (DateTime, long) Stamp() { var f = new FileInfo(FilePath); return f.Exists ? (f.LastWriteTimeUtc, f.Length) : default; }

    public void Update(Action<VaultState> change) => Update(s => { change(s); return 0; });

    /// <summary>대응표를 비운다. 쓴 번호 기록은 남긴다.</summary>
    public void Reset() => Update(s => s.Clear());

    public static string Restore(VaultState state, string text)
    {
        var map = state.Entries.ToDictionary(e => e.Token, e => e.Value);
        return TokenRe.Replace(text, m => VaultState.Lookup(t => map.GetValueOrDefault(t), m.Value) ?? m.Value);
    }

    private FileStream Lock()
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            try { return new FileStream(Path.Combine(Dir, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (DateTime.UtcNow < deadline) { Thread.Sleep(30); }
        }
    }

    private VaultState Load()
    {
        // 읽지 못하면 예외를 그대로 올린다. 빈 대응표로 넘어가면 명단이 사라진 채 '안전하다'고 판단하게 된다.
        if (!File.Exists(FilePath)) return new VaultState();
        return JsonSerializer.Deserialize<VaultState>(Unprotect(File.ReadAllBytes(FilePath)))
               ?? throw new InvalidDataException("가명 대응표를 읽을 수 없습니다.");
    }

    private void Save(VaultState state)
    {
        var tmp = FilePath + ".tmp";
        File.WriteAllBytes(tmp, Protect(JsonSerializer.SerializeToUtf8Bytes(state)));
        File.Move(tmp, FilePath, overwrite: true);
    }

    private byte[] Protect(byte[] data)
    {
        if (OperatingSystem.IsWindows())
            return ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);
        // 개발·시험용(리눅스). 배포 대상은 Windows 다.
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[data.Length];
        using var aes = new AesGcm(DevKey(), 16);
        aes.Encrypt(nonce, data, cipher, tag);
        return nonce.Concat(tag).Concat(cipher).ToArray();
    }

    private byte[] Unprotect(byte[] data)
    {
        if (OperatingSystem.IsWindows())
            return ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser);
        var plain = new byte[data.Length - 28];
        using var aes = new AesGcm(DevKey(), 16);
        aes.Decrypt(data.AsSpan(0, 12), data.AsSpan(28), data.AsSpan(12, 16), plain);
        return plain;
    }

    private byte[] DevKey()
    {
        var path = Path.Combine(Dir, "dev.key");
        if (!File.Exists(path))
        {
            File.WriteAllBytes(path, RandomNumberGenerator.GetBytes(32));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        return File.ReadAllBytes(path);
    }
}
