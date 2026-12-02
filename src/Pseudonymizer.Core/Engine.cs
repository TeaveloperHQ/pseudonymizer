namespace Pseudonymizer.Core;

public sealed record Preview(string Path, string Masked, IReadOnlyDictionary<string, int> Counts, IReadOnlyList<Candidate> Candidates, IReadOnlyList<string> Notes);
public sealed record Result(string OutputPath, int Replaced, IReadOnlyList<string> Notes);

/// <summary>원본 → 확인 → 가명 사본 → (AI 작업) → 실명 복원.</summary>
public sealed class Engine(Vault vault, Workspace workspace)
{
    public Vault Vault => vault;
    public Workspace Workspace => workspace;

    /// <summary>미리보기. 대응표를 바꾸지 않는다.</summary>
    public Preview Analyze(string path, IEnumerable<Candidate>? accepted = null)
    {
        var state = vault.Read();
        var doc = Document.Open(path);
        Learn(doc, state);
        foreach (var c in accepted ?? Array.Empty<Candidate>()) state.Register(c.Role, c.Name);
        var detector = new Detector(state);
        var hits = doc.Blocks.SelectMany(b => detector.Detect(b.Text).Where(h => Applies(b, h))).ToList();
        var counts = hits.GroupBy(h => h.Category).ToDictionary(g => g.Key, g => g.Count());
        var text = doc.AllText;
        return new Preview(path, detector.Mask(text, state, state.Manual()), counts, detector.Discover(text + "\n" + Path.GetFileNameWithoutExtension(path), state), doc.Notes);
    }

    /// <summary>교사가 확인한 뒤 부른다. 저장한 사본을 다시 열어 남은 것이 없을 때만 승인한다.</summary>
    public Result Convert(string path, IEnumerable<Candidate> accepted)
    {
        var doc = Document.Open(path);
        var replaced = 0;
        var name = "";
        var detector = vault.Update(state =>
        {
            Learn(doc, state);
            foreach (var c in accepted) state.Register(c.Role, c.Name);
            var d = new Detector(state);
            doc.Strip();
            replaced = Apply(doc, d, state);
            name = d.Mask(Detector.Normalize(Path.GetFileNameWithoutExtension(path)), state, state.Manual());
            return new Detector(state);
        });

        var ext = Path.GetExtension(path).ToLowerInvariant();
        var output = Workspace.Unique(Path.Combine(workspace.Shared, name + (ext == ".pdf" ? ".txt" : ext)));
        var temp = Path.Combine(vault.Dir, Guid.NewGuid().ToString("N") + Path.GetExtension(output));
        try
        {
            doc.Save(temp);
            var left = Document.Open(temp).Blocks.SelectMany(b => detector.Detect(b.Text, literalTokens: false).Where(h => Applies(b, h))).ToList();
            if (left.Count > 0)
                throw new DocumentException($"사본을 다시 검사하니 개인정보 {left.Count}건({string.Join("·", left.Select(h => h.Category).Distinct())})이 남아 있어 내보내지 않았습니다.");
            File.Move(temp, output);
        }
        finally { File.Delete(temp); }
        var hash = Workspace.Hash(output);
        vault.Update(s => { s.Approved.Add(hash); });
        return new Result(output, replaced, doc.Notes);
    }

    /// <summary>가명 문서를 실명으로 되돌려 3_실명복원 에 둔다. 앱에서 교사만 부른다.</summary>
    public Result Restore(string path)
    {
        var state = vault.Read();
        var doc = Document.Open(path);
        var map = state.Entries.ToDictionary(e => e.Token, e => e.Value);
        var count = 0;
        var unknown = 0;
        foreach (var b in doc.Blocks)
            foreach (var m in Vault.TokenRe.Matches(b.Text).Reverse())
                if (VaultState.Lookup(t => map.GetValueOrDefault(t), m.Value) is { } v) { b.Replace(m.Index, m.Length, v); count++; }
                else unknown++;
        var name = Vault.Restore(state, Path.GetFileNameWithoutExtension(path));
        foreach (var ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var output = Workspace.Unique(Path.Combine(workspace.Restored, name + (ext == ".pdf" ? ".txt" : ext)));
        doc.Save(output);
        return new Result(output, count, unknown > 0 ? new[] { $"대응표에 없는 가명 {unknown}개는 그대로 두었습니다." } : Array.Empty<string>());
    }

    /// <summary>명단 파일에서 이름·학번 등을 등록한다.</summary>
    public int ImportRoster(string path) => vault.Update(s => { var n = s.Known.Count; Learn(Document.Open(path), s); return s.Known.Count - n; });

    /// <summary>표의 '이름·학번·전화' 같은 열에 든 값을 대응표에 등록한다.</summary>
    private static void Learn(Document doc, VaultState state)
    {
        foreach (var grid in doc.Grids) LearnGrid(grid, state);
    }

    public static void LearnGrid(IReadOnlyList<string[]> grid, VaultState state)
    {
        var header = new Dictionary<int, string>();
        for (var y = 0; y < grid.Count; y++)
        { var row = grid[y];
            var cats = row.Select(Detector.HeaderCategory).ToArray();
            if (cats.Any(c => c != null)) // 새 제목 행. 한 시트에 표가 여럿일 수 있다.
            {
                // '성명 | 김민수' 처럼 옆 칸에 값이 오는 세로형 서식도 본다.
                // 단, 바로 아랫줄에 그 열의 값이 있으면 가로형 표다. 옆 칸("이름, 국어")은 다른 제목일 뿐이다.
                var next = y + 1 < grid.Count ? grid[y + 1] : Array.Empty<string>();
                var horizontal = Enumerable.Range(0, Math.Min(row.Length, next.Length)).Any(i => cats[i] != null && Detector.HeaderCategory(next[i]) == null && Plausible(cats[i]!, next[i]));
                if (!horizontal) for (var i = 0; i + 1 < row.Length; i++)
                    if (cats[i] != null && cats[i + 1] == null) Register(state, cats[i]!, row[i + 1]);
                for (var i = 0; i < row.Length; i++)
                    if (cats[i] != null) header[i] = cats[i]!;
                    else if (row[i].Length > 0) header.Remove(i);
                continue;
            }
            foreach (var (i, cat) in header)
                if (i < row.Length) Register(state, cat, row[i]);
        }
    }

    private const string Surnames = "김이박최정강조윤장임한오서신권황안송류전홍고문양손배백허유남심노하곽성차주우구민진지엄채원천방공현함변염여추도소석선설마길연위표명기반라왕금옥육인맹제모탁국어은편용";
    private static readonly System.Text.RegularExpressions.Regex NameHeader = new(@"^(성명|이름|학생명|학생성명|학생이름|보호자명?|보호자성명|학부모명?|교사명|담임|담임교사|담임명)$");
    private static readonly System.Text.RegularExpressions.Regex FullName = new($"^[{Surnames}][가-힣]{{2}}$");

    public static bool LooksLikeName(string v) => FullName.IsMatch(v) && !NotPeople.Contains(v);

    /// <summary>
    /// 관문용. 명단에 없는 반의 명렬표를 AI가 열었을 때를 위한 것이다. 추측하지 않는다 —
    /// 이름 열이고, 그 아래 값이 셋 이상이며 빠짐없이 사람 이름 꼴일 때만 등록한다.
    /// </summary>
    public static void LearnStrict(IReadOnlyList<string[]> grid, VaultState state)
    {
        for (var y = 0; y + 1 < grid.Count; y++)
        {
            for (var x = 0; x < grid[y].Length; x++)
            {
                var head = grid[y][x].Replace(" ", "");
                if (!NameHeader.IsMatch(head)) continue;
                var rows = new List<int>();
                for (var r = y + 1; r < grid.Count && x < grid[r].Length; r++)
                {
                    var v = grid[r][x].Replace(" ", "");
                    if (v.Length == 0 || v.All(c => c is '-' or ':')) continue;
                    if (NameHeader.IsMatch(v)) break;
                    rows.Add(r);
                }
                // 사람 이름은 거의 겹치지 않는다. 같은 말이 되풀이되는 열(구분·상태)은 이름이 아니다.
                var names = rows.Select(r => grid[r][x].Replace(" ", "")).ToList();
                // 두·네 글자 이름이 섞일 수 있다. 대부분이 이름 꼴이면 그 열 전체를 이름으로 본다.
                if (names.Count < 3 || names.Count(n => FullName.IsMatch(n) && !NotPeople.Contains(n)) * 10 < names.Count * 9) continue;
                if (names.Distinct().Count() * 10 < names.Count * 6) continue;
                if (names.Count(n => n[^1] is '을' or '를' or '는' or '이' or '에' or '의' or '로' or '가' or '다' or '된' or '한') * 2 > names.Count) continue;
                foreach (var n in names.Where(n => System.Text.RegularExpressions.Regex.IsMatch(n, "^[가-힣]{2,5}$"))) Register(state, Detector.RoleOf(head), n);
                for (var c = 0; c < grid[y].Length; c++)
                    if (Detector.HeaderCategory(grid[y][c]) is "학번")
                        foreach (var r in rows) if (c < grid[r].Length && System.Text.RegularExpressions.Regex.IsMatch(grid[r][c].Trim(), @"^\d{4,10}$")) Register(state, "학번", grid[r][c]);
            }
        }
    }

    private static readonly HashSet<string> NotPeople = new("국어 영어 수학 과학 사회 역사 도덕 윤리 음악 미술 체육 기술 가정 정보 한문 국사 지리 물리 화학 생물 지구 진로 보건 환경 독서 문학 언어 성적 점수 합계 평균 총점 등급 석차 비고 성별 번호 학년 학급 전화 주소 관계 서명 확인 날짜 여부 없음 미정 남자 여자 한국사 전학 자퇴 휴학 결석 출석 지각 조퇴 이수 우수 노력 기타 소계 구분 성명 이름 학생 교사 담임 부모".Split(' '));

    private static bool Plausible(string category, string value) => Detector.IsPerson(category)
        ? System.Text.RegularExpressions.Regex.IsMatch(value.Trim(), @"^[가-힣](?:\s?[가-힣]){1,4}$") && !NotPeople.Contains(value.Trim())
        : value.Count(char.IsDigit) >= 4;

    private static void Register(VaultState state, string category, string value)
    {
        value = Detector.Normalize(value).Trim();
        if (Vault.TokenRe.IsMatch(value)) return;
        if (NotPeople.Contains(value.Replace(" ", "")) || state.Ignored.Contains(value)) return;
        if (Detector.IsPerson(category))
        {
            var name = System.Text.RegularExpressions.Regex.Replace(value, @"\s|\(.*?\)|[*]", "");
            if (System.Text.RegularExpressions.Regex.IsMatch(name, "^[가-힣]{2,5}$")) state.Register(category, name);
            else if (System.Text.RegularExpressions.Regex.IsMatch(value, @"^[A-Za-z][A-Za-z .'-]{3,40}$")) state.Register(category, value);
        }
        else if (category == "주소" && Detector.IsAddress(value)) return; // 시·구를 남기려고 형식으로 잡는다
        else if (value.Length is >= 4 and <= 120 && value.Any(char.IsDigit)) state.Register(category, value);
    }

    // XML 속성의 숫자(좌표·ID)는 전화·학번과 구별되지 않아 이름·이메일·주민번호만 본다.
    private static bool Applies(Block b, Hit h) => !b.IsAttribute || Detector.IsPerson(h.Category) || h.Category is "이름" or "주소" or "기타";

    private static int Apply(Document doc, Detector d, VaultState state)
    {
        var n = 0;
        foreach (var b in doc.Blocks)
            foreach (var h in d.Detect(b.Text).Where(h => Applies(b, h)).Reverse())
            {
                b.Replace(h.Start, h.Length, state.Token(h, state.Manual()));
                n++;
            }
        return n;
    }
}
