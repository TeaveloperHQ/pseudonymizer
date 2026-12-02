using System.IO.Compression;
using System.Text;
using Pseudonymizer.Core;
using Pseudonymizer.Mcp;
using Xunit;

public class DocumentTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("pseu").FullName;
    readonly Engine _e;
    public DocumentTests() => _e = new Engine(new Vault(Path.Combine(_dir, "data")), new Workspace(Path.Combine(_dir, "ws")));
    public void Dispose() => Directory.Delete(_dir, true);

    string Src(string n) => Path.Combine(_e.Workspace.Originals, n);
    string Text(string n, string t) { File.WriteAllText(Src(n), t); return Src(n); }
    string Zip(string n, params (string, string)[] parts)
    {
        using var z = ZipFile.Open(Src(n), ZipArchiveMode.Create);
        foreach (var (p, t) in parts) { using var s = z.CreateEntry(p).Open(); s.Write(Encoding.UTF8.GetBytes(t)); }
        return Src(n);
    }
    static string All(string path) { using var z = ZipFile.OpenRead(path); return string.Join("\n", z.Entries.Select(e => e.FullName + new StreamReader(e.Open()).ReadToEnd())); }
    const string W = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";

    [Fact]
    public void Csv_roundtrip()
    {
        var src = Text("3-1 김민수 명단.csv", "번호,이름,학번,보호자,연락처\n1,김민수,10315,박영희,010-1234-5678\n2,이서연,10316,최정호,010-2222-3333\n");
        var r = _e.Convert(src, Array.Empty<Candidate>());
        var t = File.ReadAllText(r.OutputPath);
        foreach (var p in new[] { "김민수", "이서연", "박영희", "최정호", "10315", "010-" }) { Assert.DoesNotContain(p, t); Assert.DoesNotContain(p, r.OutputPath); }
        Assert.Matches(@"\[학생\d{3}\]", t); Assert.Matches(@"\[학부모\d{3}\]", t);
        Assert.Equal(File.ReadAllText(src), File.ReadAllText(_e.Restore(r.OutputPath).OutputPath));
    }

    [Fact]
    public void Docx_split_runs_metadata_images()
    {
        _e.Vault.Update(s => { s.Register("학생", "김민수"); });
        var p = Zip("a.docx", ("word/document.xml", $"<w:document {W}><w:body><w:p><w:r><w:t>김</w:t></w:r><w:r><w:t>민수가 왔다</w:t></w:r></w:p></w:body></w:document>"),
            ("docProps/core.xml", "<c xmlns:dc=\"u\"><dc:creator>정다은</dc:creator></c>"), ("word/media/image1.png", "PHOTO"));
        var r = _e.Convert(p, Array.Empty<Candidate>());
        var x = All(r.OutputPath);
        Assert.DoesNotContain("민수", x); Assert.DoesNotContain("정다은", x); Assert.DoesNotContain("PHOTO", x); Assert.Matches(@"\[학생\d{3}\]", x);
        Assert.Contains("김민수", All(_e.Restore(r.OutputPath).OutputPath));
    }

    [Fact]
    public void Xlsx_numeric_cells()
    {
        const string ns = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"";
        var p = Zip("a.xlsx", ("xl/workbook.xml", $"<workbook {ns}><sheets><sheet name=\"명단\"/></sheets></workbook>"),
            ("xl/sharedStrings.xml", $"<sst {ns}><si><t>이름</t></si><si><t>학번</t></si><si><t>한도윤</t></si></sst>"),
            ("xl/worksheets/sheet1.xml", $"<worksheet {ns}><sheetData><row><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"B1\" t=\"s\"><v>1</v></c></row><row><c r=\"A2\" t=\"s\"><v>2</v></c><c r=\"B2\"><v>10317</v></c></row></sheetData></worksheet>"));
        var r = _e.Convert(p, Array.Empty<Candidate>());
        var x = All(r.OutputPath);
        Assert.DoesNotContain("한도윤", x); Assert.DoesNotContain("10317", x); Assert.Contains("t=\"str\"", x);
        Assert.Contains("10317", All(_e.Restore(r.OutputPath).OutputPath));
    }

    [Fact]
    public void Hwpx_table()
    {
        const string ns = "xmlns:hp=\"http://www.hancom.co.kr/hwpml/2011/paragraph\"";
        string C(string t) => $"<hp:tc><hp:subList><hp:p><hp:run><hp:t>{t}</hp:t></hp:run></hp:p></hp:subList></hp:tc>";
        var p = Zip("a.hwpx", ("mimetype", "application/hwp+zip"), ("Contents/section0.xml", $"<s {ns}><hp:p><hp:run><hp:tbl><hp:tr>{C("성명")}{C("서지안")}</hp:tr></hp:tbl></hp:run></hp:p></s>"), ("Preview/PrvText.txt", "서지안"));
        var x = All(_e.Convert(p, Array.Empty<Candidate>()).OutputPath);
        Assert.DoesNotContain("서지안", x); Assert.StartsWith("mimetype", x);
    }

    [Fact]
    public void Numbers_never_reused_and_tokens_unambiguous()
    {
        var old = _e.Vault.Update(s => s.Issue("학생", "김민수", "t"));
        _e.Vault.Reset();
        for (var i = 0; i < 400; i++) _e.Vault.Update(s => { Assert.NotEqual(old.Number, s.Issue("학생", "사람" + i, "t").Number); });
        var now = _e.Vault.Update(s => s.Issue("학생", "최유나", "t"));
        Assert.Equal($"{old.Token} 학생{now.Number}명 [학생{now.Number}9] 최유나", Vault.Restore(_e.Vault.Read(), $"{old.Token} 학생{now.Number}명 [학생{now.Number}9] {now.Token}"));
    }

    [Theory]
    [InlineData("학번,이름,국어,수학\n30101,강지현,76,66", "강지현 30101", "국어 수학 이름")]
    [InlineData("이름,국어\n,\n강지현,90", "강지현", "국어")]
    [InlineData("이름,동아리,비고\n강지현,과학부,전학", "강지현", "과학부 동아리 비고 전학")]
    [InlineData("성명,강지현,학번,30101\n보호자,임채우,연락처,010-0000-1000", "강지현 30101 임채우 010-0000-1000", "성명 보호자 연락처")]
    [InlineData("성명,강지현", "강지현", "성명")]
    [InlineData("1학년 2반\n번호,성명,번호,성명\n1,강지현,16,한민윤", "강지현 한민윤", "번호 성명")]
    public void Table_headers(string csv, string hidden, string kept)
    {
        _e.ImportRoster(Text("a.csv", csv));
        var known = _e.Vault.Read().Known.Select(k => k.Value).ToList();
        Assert.Equal(hidden.Split(' ').OrderBy(x => x), known.OrderBy(x => x));
        Assert.All(kept.Split(' '), k => Assert.DoesNotContain(k, known));
    }

    [Fact]
    public void New_task_changes_numbers()
    {
        _e.Vault.Update(s => { s.Register("학생", "김민수"); });
        var src = Text("a.txt", "김민수");
        string Go() => File.ReadAllText(_e.Convert(src, Array.Empty<Candidate>()).OutputPath);
        var a = Go();
        Assert.Equal(a, Go());
        _e.Vault.Update(s => s.NewManual());
        Assert.NotEqual(a, Go());
    }

    [Fact]
    public void Literal_tokens_survive()
    {
        _e.Vault.Update(s => { s.Register("학생", "김민수"); });
        var src = Text("a.txt", "원문에 [학생1] 이라 적힘. 김민수");
        Assert.Equal(File.ReadAllText(src), File.ReadAllText(_e.Restore(_e.Convert(src, Array.Empty<Candidate>()).OutputPath).OutputPath));
    }

    [Fact]
    public void Vault_file_is_not_plaintext()
    {
        _e.Vault.Update(s => { s.Register("학생", "김민수"); s.Register("학번", "20240123"); });
        var raw = File.ReadAllText(Path.Combine(_e.Vault.Dir, "mapping.vault"));
        Assert.DoesNotContain("김민수", raw); Assert.DoesNotContain("20240123", raw);
    }

    [Fact]
    public void Concurrent_processes_do_not_lose_entries()
    {
        Parallel.For(0, 20, i => new Vault(_e.Vault.Dir).Update(s => { s.Issue("학생", "가나다" + (char)('가' + i), "t"); }));
        Assert.Equal(20, _e.Vault.Read().Entries.Select(x => x.Number).Distinct().Count());
    }

    [Fact]
    public void Mcp_serves_only_approved_files()
    {
        var t = new Tools(_e);
        _e.Vault.Update(s => { s.Register("학생", "김민수"); });
        var r = _e.Convert(Text("a.txt", "김민수 상담"), Array.Empty<Candidate>());
        Assert.Matches(@"\[학생\d{3}\] 상담", t.ReadDocument("a.txt"));
        File.WriteAllText(Path.Combine(_e.Workspace.Shared, "raw.txt"), "실명 그대로");
        Assert.StartsWith("오류", t.ReadDocument("raw.txt"));
        Assert.DoesNotContain("raw.txt", t.ListDocuments());
        foreach (var bad in new[] { "../1_원본/a.txt", "..\\1_원본\\a.txt", "/etc/passwd", "C:\\x.txt" }) Assert.StartsWith("오류", t.ReadDocument(bad));
        File.AppendAllText(r.OutputPath, "바뀜");
        Assert.StartsWith("오류", t.ReadDocument("a.txt"));
        Assert.StartsWith("저장", t.WriteDocument("결과.md", "[학생1]"));
    }

    static readonly string[] Cities = { "서울시 강남구", "경기도 수원시 영통구", "충청남도 홍성군", "부산광역시 해운대구", "강원특별자치도 춘천시" };

    [Theory]
    [InlineData("서울시 강남구 테헤란로 12", "테헤란로 12")]
    [InlineData("서울특별시 강남구 테헤란로 12, 101동 202호", "테헤란로 12, 101동 202호")]
    [InlineData("경기도 수원시 영통구 광교중앙로 248번길 7-2 광교아파트 1203동 1501호", "광교중앙로 248번길 7-2 광교아파트 1203동 1501호")]
    [InlineData("충청남도 홍성군 홍북읍 신경리 123-4번지", "홍북읍 신경리 123-4번지")]
    [InlineData("부산 해운대구 우동 1408", "우동 1408")]
    [InlineData("서울 강남구 역삼로25길 46, 3층 301호 (역삼동)", "역삼로25길 46, 3층 301호 (역삼동)")]
    [InlineData("래미안아파트 101동 202호", "래미안아파트 101동 202호")]
    [InlineData("010-1234-5678", "010-1234-5678")] [InlineData("01012345678", "01012345678")] [InlineData("010 1234 5678", "010 1234 5678")] [InlineData("010.1234.5678", "010.1234.5678")]
    [InlineData("+82-10-1234-5678", "+82-10-1234-5678")] [InlineData("02-123-4567", "02-123-4567")] [InlineData("(031)123-4567", "(031)123-4567")] [InlineData("연락처: 0311234567", "0311234567")]
    [InlineData("3학년 1반 5번", "5")] [InlineData("학번: 30105", "30105")]
    public void Four_kinds(string text, string hidden)
    {
        var hits = new Detector(new VaultState()).Detect($"내용 {text} 끝", false, false);
        Assert.Equal(hidden, Assert.Single(hits) is var h ? $"내용 {text} 끝".Substring(h.Start, h.Length).Trim() : "");
    }

    [Theory]
    [InlineData("2026-12-01 회의, 3학년 2반 1교시")] [InlineData("버전 1-2-2, 0.06201171875")] [InlineData("예산 30105원, 2105명, 3010.5점")] [InlineData("새로 3명, 앞으로 2주, 자동 12회")]
    [InlineData("서울시 교육청 2026년 계획")] [InlineData("우리 구 활동 10시간, 학교로 5분")] [InlineData("국어 1단원 101쪽, 강당 2층 회의실")] [InlineData("2024년 3105 2025")]
    public void Other_data_is_untouched(string t)
    {
        var st = new VaultState(); st.Register("학생", "김민수"); st.Register("학번", "30105"); st.Register("학번", "2105"); st.Register("학번", "3105");
        Assert.Empty(new Detector(st).Detect(t, false, false));
    }

    [Fact]
    public void Id_keeps_class_and_links_seat()
    {
        _e.Vault.Update(s => { s.Register("학번", "30105"); });
        var t = "30105, 3학년 1반 5번, 3학년 01반 05번, 2105 김민수";
        var o = _e.Vault.Update(s => { s.Register("학생", "김민수"); s.Register("학번", "2105"); return new Detector(s).Mask(t, s, "t"); });
        var m = System.Text.RegularExpressions.Regex.Match(o, @"^\[학번3학년01반-(\d+)\], 3학년 1반 \[학번3학년01반-\1-번호\]번, 3학년 01반 \[학번3학년01반-\1-번호2\]번, \[학번\d+\] \[학생\d+\]$");
        Assert.True(m.Success, o);
        Assert.Equal(t, Vault.Restore(_e.Vault.Read(), o));
    }

    [Fact]
    public void Address_keeps_region_and_roundtrips()
    {
        foreach (var c in Cities)
        {
            var t = $"{c} 중앙로 12-3, 101동 202호 거주";
            var o = _e.Vault.Update(s => new Detector(s).Mask(t, s, "t"));
            Assert.StartsWith(c + " [주소", o); Assert.EndsWith("] 거주", o);
            Assert.Equal(t, Vault.Restore(_e.Vault.Read(), o));
        }
    }

    [Fact] public void Dates_are_not_touched() => Assert.Empty(new Detector(new VaultState()).Detect("2026-12-01 회의, 3학년 2반"));

    [Theory]
    [InlineData("a.hwp")] [InlineData("a.xls")] [InlineData("a.xlsm")]
    public void Unsupported_refused(string n) => Assert.Throws<DocumentException>(() => _e.Analyze(Text(n, "x")));

    [Fact]
    public void Two_syllable_names()
    {
        _e.Vault.Update(s => { s.Register("학생", "이유"); });
        var d = new Detector(_e.Vault.Read());
        Assert.Single(d.Detect("이유 학생이")); Assert.Empty(d.Detect("아이유의 노래"));
    }
}

public class SelfInstallTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("inst").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    string F(string name, string text) { var p = Path.Combine(_dir, name); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); return p; }

    [Fact]
    public void Downloaded_exe_installs_then_hands_off()
    {
        var target = SelfInstall.DefaultTarget(Path.Combine(_dir, "local"));
        var v1 = F("Downloads/TeaveloperPseudonymizer.exe", "v1");
        Assert.Equal(SelfInstall.Step.ReplaceAndLaunch, SelfInstall.Plan(v1, target, true));
        SelfInstall.Copy(v1, target);
        Assert.Equal("v1", File.ReadAllText(target));
        Assert.False(File.Exists(target + ".new"));
        Assert.Equal(SelfInstall.Step.Launch, SelfInstall.Plan(v1, target, true));          // 같은 판 → 사본을 켠다
        Assert.Equal(SelfInstall.Step.RunHere, SelfInstall.Plan(target, target, true));     // 사본 자신(로그인 자동 실행)
        var v2 = F("Downloads/TeaveloperPseudonymizer (1).exe", "v2");
        Assert.Equal(SelfInstall.Step.ReplaceAndLaunch, SelfInstall.Plan(v2, target, true)); // 새 판 → 바꿔 끼운다
        Assert.Equal(SelfInstall.Step.RunHere, SelfInstall.Plan(v2, target, false));        // 꺼 두었으면 그 자리에서
        Assert.Equal(SelfInstall.Step.RunHere, SelfInstall.Plan(F("dotnet", "x"), target, true));
        Assert.Equal(SelfInstall.Step.RunHere, SelfInstall.Plan(null, target, true));
    }
}
