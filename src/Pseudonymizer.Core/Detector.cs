using System.Text;
using System.Text.RegularExpressions;

namespace Pseudonymizer.Core;

/// <summary>
/// Owner 가 있으면 다른 값의 일부를 쓴 것이다(성 뺀 이름, '5번').
/// Weak 는 보통 숫자와 구별되지 않는 것(네 자리 학번, 3-1-5) — 같은 줄에 사람이나 '학번'이 있을 때만 센다.
/// </summary>
public sealed record Hit(int Start, int Length, string Category, string Value, string? Owner = null, bool Weak = false);

/// <summary>명단에 없지만 이름으로 보이는 말. Sure 는 호칭·표 제목 같은 근거가 있는 경우.</summary>
public sealed record Candidate(string Name, string Role, bool Sure);

/// <summary>네트워크도 모델도 쓰지 않는 로컬 탐지기. 애매하면 가리는 쪽을 택한다.</summary>
public sealed class Detector
{
    public static readonly string[] Roles = { "학생", "교사", "교직원", "학부모", "외부인" };
    public static bool IsPerson(string category) => Array.IndexOf(Roles, category) >= 0;
    /// <summary>교사가 직접 넣을 때 고르는 구분. '기타'는 사람 이름 규칙(성 뺀 이름 등) 없이 적은 그대로 가린다.</summary>
    public static readonly string[] Kinds = [.. Roles, "기타"];

    private const string Particles = "은|는|이|가|을|를|의|와|과|도|만|에|께|에게|께서|한테|랑|이랑|으로|로|야|아|이는|이가|이를|이의|이와|이도|이에게|이랑|군|양|님|씨|쌤|학생|선생|교사|어머|아버|학부모|보호자|부장|담임|주무관|실장";
    private const string Surnames = "김이박최정강조윤장임한오서신권황안송류전홍고문양손배백허유남심노하곽성차주우구민진지엄채원천방공현함변염여추도소석선설마길연위표명기반라왕금옥육인맹제모탁국어은편용";

    // 주소: 시·군·구까지는 남기고 그 아래(집을 가리키는 부분)만 가린다. 지역별 집계가 되어야 한다.
    private const string Region = @"(?:서울|부산|대구|인천|광주|대전|울산|세종|경기|강원|충북|충남|충청북|충청남|전북|전남|전라북|전라남|경북|경남|경상북|경상남|제주)(?:특별자치시|특별자치도|특별시|광역시|시|도)?";
    private const string City = @"[가-힣]{1,5}(?:시|군|구)";
    private const string Road = @"[가-힣A-Za-z0-9·]{1,15}(?:대로|로|길)\s?(?:\d{1,4}번?(?:가|나|다)?길\s?)?(?:지하\s?)?\d{1,4}(?:-\d{1,4})?(?!\d)";
    private const string Lot = @"(?:[가-힣]{1,5}(?:읍|면)\s)?[가-힣]{1,6}\d{0,2}(?:동|리|가)\s(?:산\s?)?\d{1,4}(?:-\d{1,4})?(?!\d)(?:번지)?";
    private const string House = @"(?:\s?\d{1,4}동)?(?:[,\s]{0,2}(?:지하\s?|B)?\d{1,3}층)?(?:[,\s]{0,2}\d{1,4}호)";
    private const string Detail = @"(?:[,\s]{0,2}\([^()\n]{1,30}\))?(?:[,\s]{1,2}[가-힣A-Za-z0-9]{1,14}(?=[,\s]{0,2}\d{1,4}(?:동|호)))?(?:[,\s]{0,2}" + House + @")?(?:\s?\([^()\n]{1,30}\))?";

    private static readonly Regex Literal = Vault.TokenRe;
    private static readonly Regex Phone = R(@"(?<![\d.])(?:(?:\+82[-.\s]?|0)1[016789][-.)\s]{0,2}\d{3,4}[-.\s]?\d{4}|\(?0(?:2|[3-6][1-5]|70)[-.)]\s?\d{3,4}[-.]\d{4}|(?<=(?:전화|연락처|TEL|Tel|tel)\s{0,2}[:：]?\s{0,2})0\d{8,10})(?![\d])");
    private static readonly Regex Seat = R(@"([1-6])\s?학년\s?(\d{1,2})\s?반\s?(\d{1,2})(?=\s?번)");
    private static readonly Regex Dashed = R(@"(?<![\d.-])[1-6]-\d{1,2}-\d{1,2}(?![\d.-])");
    private static readonly Regex Labeled학번 = R(@"(?<=학번\s{0,2}[:：(]?\s{0,2})\d{4,10}(?!\d)");
    private static readonly Regex Address = R($@"(?:{Region}\s(?:{City}\s){{0,2}}|(?:{City}\s){{1,2}})(?<d>(?:{Road}|{Lot}){Detail})");
    private static readonly Regex Apartment = R($@"[가-힣A-Za-z0-9]{{2,14}}\s?\d{{1,4}}동\s?\d{{1,4}}호");
    public static bool IsAddress(string s) => Address.IsMatch(s);

    private static bool Any(string s, string words) => s.AsSpan().IndexOfAny(words) >= 0;

    private static void Structured(string s, List<Hit> all, bool literalTokens)
    {
        void Put(Regex re, string cat, bool weak = false) { foreach (Match m in re.Matches(s)) all.Add(new Hit(m.Index, m.Length, cat, m.Value.Trim(), null, weak)); }
        if (literalTokens && s.Contains('[')) Put(Literal, "표기");
        if (!Any(s, "0123456789")) return;
        Put(Phone, "전화");
        if (s.Contains("학번", StringComparison.Ordinal)) Put(Labeled학번, "학번");
        if (s.Contains('-')) Put(Dashed, "학번", true);
        if (s.Contains("학년", StringComparison.Ordinal))
            foreach (Match m in Seat.Matches(s))
            {
                var g = m.Groups[3];
                all.Add(new Hit(g.Index, g.Length, "학번", g.Value, $"{m.Groups[1].Value}{int.Parse(m.Groups[2].Value):00}{int.Parse(g.Value):00}"));
            }
        if (Any(s, "로길동리가"))
            foreach (Match m in Address.Matches(s)) { var d = m.Groups["d"]; all.Add(new Hit(d.Index, d.Length, "주소", d.Value.Trim())); }
        if (s.Contains('호') && s.Contains('동')) Put(Apartment, "주소");
    }

    /// <summary>약한 것은 같은 줄에 사람·학번이 있을 때만 남긴다.</summary>
    private static void DropWeak(string s, List<Hit> all)
    {
        if (!all.Any(h => h.Weak)) return;
        var strong = all.Where(h => !h.Weak && (IsPerson(h.Category) || h.Category is "이름" or "학번")).ToList();
        all.RemoveAll(h =>
        {
            if (!h.Weak) return false;
            var from = h.Start == 0 ? 0 : s.LastIndexOf('\n', h.Start - 1) + 1;
            var to = s.IndexOf('\n', h.Start); if (to < 0) to = s.Length;
            return !strong.Any(x => x.Start >= from && x.Start < to) && s.IndexOf("학번", from, to - from, StringComparison.Ordinal) < 0;
        });
    }

    private static Regex R(string p) => new(p, RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly Trie _trie = new();
    private static readonly string[] ParticleList = Particles.Split('|');
    // 이름으로도 쓰이지만 보통말인 것. '지원이가' 처럼 사람을 부르는 꼴일 때만 가린다.
    private static readonly HashSet<string> Words = new(("하늘 지혜 사랑 이슬 보람 나라 우리 하나 기쁨 소리 바다 가을 여름 겨울 아름 미소 소망 은혜 진실 정의 유리 보라 세계 인정 지원 수정 진행 시작 예지 진주 세종 " +
        "전주 강원 경기 유지 주장 지수 인수 상수 동기 성인 미리 정리 조리 의지 재료 자연 단비 공정 정보 이유 사이 주의 지도 기준 기본 조사 조건 조정 주요 주소 서로 서버 문제 문서 문자 방법 방향 한글 한국 안전 안내 " +
        "전체 전화 정도 정확 현재 현황 시간 시기 수준 수업 수학 과학 성적 성공 성민 이상 이하 이후 이용 이동 이름 장소 장애 원인 원본 공유 구분 구조 함수 변수 유형 유일 노력 도구 도움 여기 어디 신규 신청 화면 파일 항목 모두 모든 가정 " +
        "진리 진로 명시 명단 소원 소유 소중 다정 다운 다음 서류 서명 연구 연결 연수 예상 예정 예시 준비 준수 수진 시원 시선 주연 주인 주제 세상 세대 영어 영상 영역 태도 혜택 효과 희망 현실 현장 해결 해당 지정 지속 지역 지금 " +
        "민원 민주 선정 선택 선물 경우 경로 경험 윤리 은행 재미 재정 채점 최선 최종 규정 규칙 가능 가지 나이 나비 보기 보호 새벽 초록 햇살 샛별 한결 슬기 두리 누리 마루 도담 아라 은하 별이 국어 사회 역사 음악 미술 체육 기술 건강 " +
        "재현 시연 재연 진영 승리 우주 우수 이해 이어 으로 하지 하기 하는 이다 있다 없다 된다 한다").Split(' '));

    public static bool Particle(string s, int end)
    {
        if (end >= s.Length || s[end] is < '가' or > '힣') return true;
        foreach (var p in ParticleList) if (string.CompareOrdinal(s, end, p, 0, p.Length) == 0) return true;
        return false;
    }

    private static readonly string[] Suffixes = { "이가", "이는", "이를", "이의", "이와", "이랑", "이도", "이한테", "이에게", "이네", "이야", "아,", "야,", "아!", "야!", "군", "양", "님", "쌤", "학생", " 학생", " 선생", "선생", " 어머", "어머", " 아버", "아버" };
    public static bool PersonSuffix(string s, int end)
    {
        foreach (var p in Suffixes) if (string.CompareOrdinal(s, end, p, 0, p.Length) == 0) return true;
        return false;
    }

    public Detector(VaultState state)
    {
        foreach (var k in state.Known) _trie.Add(k, null!, k.Value.Length == 2 && Words.Contains(k.Value));
        // 성 빼고 부르는 이름('민수가'). 같은 이름이 둘이면 누구인지 정할 수 없어 [이름N] 으로 둔다.
        foreach (var g in state.Known.Where(k => IsPerson(k.Category) && k.Value.Length == 3 && k.Value.All(c => c is >= '가' and <= '힣')).GroupBy(k => k.Value[1..]))
        {
            var one = g.Take(2).Count() == 1 ? g.First() : null;
            _trie.Add(new Known(one?.Category ?? "이름", g.Key), one?.Value!, Words.Contains(g.Key), given: true); // 띄어 쓴 것은 보지 않는다("가 빈 칸")
        }
    }

    /// <param name="weakAlways">문서 사본처럼 칸마다 따로 볼 때. 줄 문맥이 없으므로 약한 것도 가린다.</param>
    public List<Hit> Detect(string text, bool literalTokens = true, bool weakAlways = true)
    {
        var all = new List<Hit>();
        _trie.Find(text, all);
        Structured(text, all, literalTokens);
        if (!weakAlways) DropWeak(text, all);

        var picked = new List<Hit>();
        var end = 0;
        if (all.Count == 0) return picked;
        foreach (var h in all.OrderBy(h => h.Start).ThenByDescending(h => h.Length))
        {
            if (h.Start < end) continue;
            picked.Add(h);
            end = h.Start + h.Length;
        }
        return picked;
    }

    /// <summary>찾은 것을 가명으로 바꾼다. 새 값은 대응표에 등록한다.</summary>
    public string Mask(string text, VaultState state, string task, bool literalTokens = true)
    {
        var sb = new StringBuilder();
        var pos = 0;
        foreach (var h in Detect(text, literalTokens))
        {
            sb.Append(text, pos, h.Start - pos).Append(state.Token(h, task));
            pos = h.Start + h.Length;
        }
        return sb.Append(text, pos, text.Length - pos).ToString();
    }

    public static bool IsPhone(string s) => Phone.Match(s) is { Success: true } m && m.Length == s.Length;
    public static string Normalize(string s) => s.Normalize(NormalizationForm.FormC);

    // ── 명단에 없는 이름 찾기 ──

    private static readonly Regex Titled = R($@"(?<![가-힣])([{Surnames}][가-힣]{{1,2}}?)\s?\(?(학생|군|양|선생님|선생|교사|담임|부장|교감|교장|쌤|어머니|어머님|아버지|아버님|학부모|보호자|주무관|실무사|행정실장|조리사|강사)(?![가-힣]{{3,}})");
    private static readonly Regex Labeled = R($@"(성명|이름|학생명|학생|보호자|학부모|담임|담임교사|교사|작성자|상담자|어머니|어머님|아버지|모|부|주무관|강사)\s?[:：]?\s?([{Surnames}][가-힣]{{1,2}})(?=(?:{Particles})?(?![가-힣]))");
    private static readonly Regex Loose = R($@"(?<![가-힣])([{Surnames}][가-힣]{{2}})(?=(?:{Particles})?(?![가-힣]))");
    private static readonly HashSet<string> NotNames = new(("모든 여러 다른 어느 이런 해당 신입 전입 남은 우수한 성실한 고등 공부 기존 주변 일부 이들 그런 학생 학년 학교 교사 교육 선생 담임 전화 성명 이름 주소 보호자 학부모 정보 이번 이후 이상 이하 전체 오늘 오전 오후 지도 상담 수업 성적 조사 이유 우리 하지 정도 " +
        "선생님 어머니 아버지 주무관 이러한 이렇게 그리고 하지만 우리반 조사서 안내문 신청서 동의서 전화번 진로와 성적표 지난주 이번주 주민등 생활기 도서관 전학년 전교생 한국사 영어과 문제를 정보를 유의사 기초학 전입생 " +
        "하였다 이었다 하였음 하겠음 성실함 성실히 하는데 원하는 하였고 이해력 연구부 공부를 선택한 현재는 이라고 하면서 " +
        "공개수 공동체 인성부 정기고 여학생 남학생 고등학 신입생 장학금 전문가 주말에 방과후 이동수 설문조").Split(' ', StringSplitOptions.RemoveEmptyEntries));

    public static string RoleOf(string clue) => clue switch
    {
        _ when Regex.IsMatch(clue, "보호자|학부모|어머|아버|^모$|^부$|부모|모친|부친") => "학부모",
        _ when Regex.IsMatch(clue, "행정|주무관|실무사|조리|직원|영양사|지킴이") => "교직원",
        _ when Regex.IsMatch(clue, "강사|외부|업체|방문|민원") => "외부인",
        _ when Regex.IsMatch(clue, "선생|교사|담임|부장|교감|교장|쌤|작성자|상담자|교원") => "교사",
        _ => "학생",
    };

    public List<Candidate> Discover(string text, VaultState state)
    {
        var known = state.Known.Select(e => e.Value).ToHashSet();
        var found = new Dictionary<string, Candidate>();
        void Put(string name, string clue, bool sure)
        {
            if (NotNames.Contains(name) || known.Contains(name) || state.Ignored.Contains(name)) return;
            if (!found.TryGetValue(name, out var old) || (sure && !old.Sure))
                found[name] = new Candidate(name, RoleOf(clue), sure);
        }
        foreach (Match m in Titled.Matches(text)) Put(m.Groups[1].Value, m.Groups[2].Value, true);
        foreach (Match m in Labeled.Matches(text)) Put(m.Groups[2].Value, m.Groups[1].Value, true);
        foreach (Match m in Loose.Matches(text)) Put(m.Groups[1].Value, "", false);
        return found.Values.OrderByDescending(c => c.Sure).ThenBy(c => c.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>표의 제목 칸이 개인정보 열이면 그 분류를 돌려준다. 이름 열은 역할을 돌려준다.</summary>
    public static string? HeaderCategory(string header)
    {
        var h = Regex.Replace(header, @"[\s()（）*·:]", "");
        if (h.Length is 0 or > 14) return null;
        if (Regex.IsMatch(h, "전화|연락처|휴대폰|핸드폰|휴대전화")) return "전화";
        if (Regex.IsMatch(h, "주소|거주지")) return "주소";
        if (Regex.IsMatch(h, "학번|학적번호|개인번호|나이스번호")) return "학번";
        if (Regex.IsMatch(h, "성명|이름|학생명|교사명|보호자명|담임$|^학생$|^보호자$|^교사$|^담당교사$|^학부모$|^어머니$|^아버지$|^부모$|^모$|^부$")
            && !Regex.IsMatch(h, "학교명|과목|동아리|파일|활동")) return RoleOf(h);
        return null;
    }
}
