using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Cove.Data.Planning;
using Cove.Connectors.Readiness;
using Cove.Data.Queries;
using Cove.Reporting;
using Cove.Reporting.Writers;

namespace Cove.ReportTests;

public sealed partial class PdfTests
{
    /// <summary>Reads a document back through its own cross-reference table, as a viewer does.</summary>
    private sealed record Parsed(string Raw, Dictionary<int, string> Objects, List<string> Pages)
    {
        public static Parsed Read(byte[] bytes)
        {
            var raw = Encoding.Latin1.GetString(bytes);
            Assert.StartsWith("%PDF-", raw, StringComparison.Ordinal);
            Assert.EndsWith("%%EOF", raw.TrimEnd('\n'), StringComparison.Ordinal);
            var start = int.Parse(raw[(raw.LastIndexOf("startxref\n", StringComparison.Ordinal) + 10)..].Split('\n')[0], CultureInfo.InvariantCulture);
            Assert.Equal("xref\n", raw.Substring(start, 5));
            var lines = raw[start..].Split('\n');
            var count = int.Parse(lines[1].Split(' ')[1], CultureInfo.InvariantCulture);
            Assert.Contains($"/Size {count} ", raw[start..], StringComparison.Ordinal);
            var objects = new Dictionary<int, string>();
            Assert.Equal("0000000000 65535 f ", lines[2]);
            for (var i = 1; i < count; i++)
            {
                Assert.Equal(19, lines[2 + i].Length); // 20 bytes with the line feed, as the format requires
                var offset = int.Parse(lines[2 + i][..10], CultureInfo.InvariantCulture);
                var header = $"{i} 0 obj\n";
                Assert.Equal(header, raw.Substring(offset, header.Length));
                var body = raw[(offset + header.Length)..];
                objects[i] = body[..body.IndexOf("\nendobj\n", StringComparison.Ordinal)];
            }
            var pages = new List<string>();
            foreach (Match kid in Reference().Matches(objects[2][objects[2].IndexOf("/Kids", StringComparison.Ordinal)..]))
            {
                var page = objects[int.Parse(kid.Groups[1].Value, CultureInfo.InvariantCulture)];
                var content = objects[int.Parse(ContentsReference().Match(page).Groups[1].Value, CultureInfo.InvariantCulture)];
                var length = int.Parse(LengthValue().Match(content).Groups[1].Value, CultureInfo.InvariantCulture);
                var from = content.IndexOf("stream\n", StringComparison.Ordinal) + 7;
                Assert.Equal("\nendstream", content[(from + length)..]);
                pages.Add(content.Substring(from, length));
            }
            return new Parsed(raw, objects, pages);
        }

        /// <summary>All shown strings joined with spaces, unescaped.</summary>
        public string Text() => string.Join(' ', Pages.SelectMany(p => Shown().Matches(p).Select(m => Unescape(m.Groups[1].Value))));

        private static string Unescape(string s) => Escaped().Replace(s, m => m.Groups[1].Value is { Length: 3 } octal ? ((char)Convert.ToInt32(octal, 8)).ToString() : m.Groups[1].Value);
    }

    [GeneratedRegex(@"(\d+) 0 R")] private static partial Regex Reference();
    [GeneratedRegex(@"/Contents (\d+) 0 R")] private static partial Regex ContentsReference();
    [GeneratedRegex(@"/Length (\d+)")] private static partial Regex LengthValue();
    [GeneratedRegex(@"Td \(((?:\\.|[^\\()])*)\) Tj")] private static partial Regex Shown();
    [GeneratedRegex(@"\\([0-7]{3}|.)")] private static partial Regex Escaped();

    [Fact]
    public void Executive_summary_reads_back_with_each_metric_in_its_own_section()
    {
        var document = new ReportDocument(TestData.Metadata(ReportKinds.ExecutiveReadiness, "pdf"), ReportBuilders.Executive(TestData.Executive()), null);
        var pdf = Parsed.Read(PdfReportWriter.Write(document));
        var text = pdf.Text();
        foreach (var expected in new[] { "Executive readiness", "synthetic demo data", "How much COVE can see", "Servers that accept quantum-safe key exchange", "Key exchange that connections used", "Key exchange confirmed as completed", "Quantum-safe proof of identity", "Policy results",
            "60.0% (6 of 10)", "71.4% (5 of 7)", "50.0% (1 of 2)", "50.0% (2 of 4)", "No current test", "No evidence", "Unconfirmed", "FICTIONAL-EXC-014", "2026.12-test", "rpt-000007" })
            Assert.Contains(expected, text, StringComparison.Ordinal);
        Assert.Contains("/Lang (en-US)", pdf.Objects[1], StringComparison.Ordinal);
        Assert.Contains("/Title (Executive readiness - West Region \\(synthetic\\) - rpt-000007)", pdf.Objects[5], StringComparison.Ordinal);
        for (var i = 0; i < pdf.Pages.Count; i++) Assert.Contains($"(Page {i + 1} of {pdf.Pages.Count})", pdf.Pages[i], StringComparison.Ordinal);
    }

    [GeneratedRegex(@"q [-0-9. ]+ cm 0\.063 0\.137 0\.22 rg [-0-9. mch]+ f 0\.957 0\.357 0\.176 rg [-0-9. mch]+ f Q\n")] private static partial Regex MarkDrawn();

    [Fact]
    public void Every_page_carries_the_mark_once_beside_the_name()
    {
        var document = new ReportDocument(TestData.Metadata(ReportKinds.ExecutiveReadiness, "pdf"), ReportBuilders.Executive(TestData.Executive()), null);
        var pdf = Parsed.Read(PdfReportWriter.Write(document));
        Assert.True(pdf.Pages.Count > 1);
        // One saved state with one matrix and two fills on each page: the bands in ink, the fold in orange.
        foreach (var page in pdf.Pages) Assert.Single(MarkDrawn().Matches(page));
    }

    [Fact]
    public void A_rate_without_a_denominator_prints_not_applicable()
    {
        var text = Parsed.Read(PdfReportWriter.Write(new ReportDocument(TestData.Metadata(ReportKinds.ExecutiveReadiness, "pdf"), ReportBuilders.Executive(TestData.Executive(flows: 0)), null))).Text();
        Assert.Contains("N/A (0 of 0)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("0.0% (0 of 0)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("NaN", text, StringComparison.Ordinal);
    }

    private static ReportDocument Executive(ExecutiveData data) => new(TestData.Metadata(ReportKinds.ExecutiveReadiness, "pdf"), ReportBuilders.Executive(data), null);
    private static string PageText(Parsed pdf, int page) => (pdf with { Pages = [pdf.Pages[page]] }).Text();

    [Fact]
    public void The_front_page_answers_a_leaders_questions_on_one_page()
    {
        var pdf = Parsed.Read(PdfReportWriter.Write(Executive(TestData.Executive())));
        var front = PageText(pdf, 0);
        foreach (var expected in new[] { "2 of 4 server addresses accept quantum-safe key exchange", "about key exchange only, not about certificates", "Accept it: 2", "Do not accept it: 1", "No current test: 1",
            "1 of 4", "1 of them could not be judged", "60.0% (6 of 10)", "Largest gap: secret until 2041-12-31, about 14 years after the earliest fix (2027-09-20).", "systems hold such data. The migration plan report names them.",
            "Assumed threat date: 2035. 2 of 5 systems are exposed", "for up to 6 years and 11 months", "For 1 more, it is not known",
            "10,000 USD", "With earlier months the plan is 12,500 USD", "Key exchange 2027-04-15 (in doubt); Signatures 2027-09-01; TLS upgrades 2027-03-01", "2027-09-20", "1 step is marked done without full evidence",
            "2 more connections are not matched to a system", "What is not known", "These figures cover only what is connected to COVE", "made-up sample files, not from live evidence" })
            Assert.Contains(expected, front, StringComparison.Ordinal);
        // The page goes to readers who may not open the list of systems: it gives the size of the risk and names none.
        // At most three gaps are listed, and one system counts once however many data sets it has.
        Assert.DoesNotContain("Timekeeping", front, StringComparison.Ordinal);
        Assert.DoesNotContain("Payroll: secret", front, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(front, "Largest gap: secret"));
        Assert.DoesNotContain("Fourth", front, StringComparison.Ordinal);
        Assert.DoesNotContain("How much COVE can see", front, StringComparison.Ordinal);
        Assert.Contains("How much COVE can see", PageText(pdf, 1), StringComparison.Ordinal);
    }

    [Fact]
    public void The_front_page_does_not_count_a_certificate_with_a_withdrawn_draft()
    {
        var safe = TestData.Certificate(1, "postQuantum", "postQuantum");
        var draft = TestData.Certificate(2, "postQuantum", "postQuantum") with { SubjectKeyWeaknessReason = "This is a withdrawn draft." };
        var front = PageText(Parsed.Read(PdfReportWriter.Write(Executive(TestData.Executive() with { Certificates = [safe, draft] }))), 0);
        Assert.Contains("1 of 2", front, StringComparison.Ordinal);
        Assert.DoesNotContain("could not be judged", front, StringComparison.Ordinal);
    }

    [Fact]
    public void The_front_page_says_not_known_and_why_when_there_is_no_data()
    {
        var front = PageText(Parsed.Read(PdfReportWriter.Write(Executive(TestData.Executive(flows: 0) with { Synthetic = false }))), 0);
        foreach (var expected in new[] { "Not known: no server addresses found yet", "This site has no certificate on record yet", "No connection to a known system was seen", "Nobody has stated how long", "No threat date is set", "The plan has no budget line", "The plan has no steps with dates",
            "No data source has delivered live evidence yet" })
            Assert.Contains(expected, front, StringComparison.Ordinal);
        // No figure is printed for something nobody knows. The page number and the dates are the only digits.
        Assert.DoesNotMatch(@"\b0\b|%", front);
    }

    [Fact]
    public void The_front_page_says_what_the_server_figure_was_when_an_earlier_day_is_on_record()
    {
        var data = TestData.Executive();
        static CapabilityDayDto Day(int day, int offered, int negative, int untested)
        {
            var all = new CapabilityCountsDto(offered, 0, negative, 0, untested, 0);
            return new(new DateOnly(2026, 11, day), TestData.Generated, all, all, new(0, 0, 0, 0, 0, 0));
        }
        string Front(params CapabilityDayDto[] days) => PageText(Parsed.Read(PdfReportWriter.Write(Executive(data with { ServerDays = days }))), 0);
        // The first day has no result at all, so it is not a zero to compare with.
        Assert.Contains("The figure was 1 of 3 on 2026-11-05.", Front(Day(1, 0, 0, 3), Day(5, 1, 1, 1), Day(24, 2, 1, 1)), StringComparison.Ordinal);
        Assert.Contains("The figure was the same on 2026-11-05.", Front(Day(5, 2, 1, 1), Day(24, 2, 1, 1)), StringComparison.Ordinal);
        Assert.DoesNotContain("The figure was", Front(Day(24, 2, 1, 1)), StringComparison.Ordinal);
    }

    [Fact]
    public void The_front_page_counts_the_servers_that_still_accept_classical_key_exchange()
    {
        var data = TestData.Executive();
        static EndpointCapabilityDto Server(int id, string state) => new(TestData.Id(id), "a.example.test", 443, "gw", null, null, "offered", ["X25519MLKEM768"], [], "") { Classical = ClassicalFallback.NotTested with { State = state } };
        string Front(params EndpointCapabilityDto[] servers) => string.Join(' ', PageText(Parsed.Read(PdfReportWriter.Write(Executive(data with { Capability = data.Capability with { Endpoints = servers } }))), 0).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("Of the 2 that accept it, 1 still accept classical key exchange too, 0 require quantum-safe, and for 1 it is not known.", Front(Server(30, "alsoClassical"), Server(31, "notKnown")), StringComparison.Ordinal);
        // No test says anything: the warning in general, and no zero that reads as a result.
        var general = Front(Server(30, "notKnown"), Server(31, "notKnown"));
        Assert.Contains("A server that accepts it can still talk to some clients without it.", general, StringComparison.Ordinal);
        Assert.DoesNotContain("still accept classical", general, StringComparison.Ordinal);
    }

    [Fact]
    public void The_front_page_words_the_threat_date_for_every_outcome()
    {
        string Front(ExposureSummaryDto s) => PageText(Parsed.Read(PdfReportWriter.Write(Executive(TestData.Executive() with { Threat = s }))), 0);
        Assert.Contains("1 of 1 system is exposed", Front(new(1, 1, 0, 0, 0, 0, 12)), StringComparison.Ordinal);
        Assert.Contains("for up to 12 days", Front(new(1, 1, 0, 0, 0, 0, 12)), StringComparison.Ordinal);
        Assert.Contains("None of the 3 systems that could be judged is exposed", Front(new(3, 0, 3, 0, 0, null, null)), StringComparison.Ordinal);
        Assert.Contains("is missing for all of them", Front(new(2, 0, 0, 2, 0, null, null)), StringComparison.Ordinal);
        Assert.Contains("It is not known which systems are exposed", Front(new(0, 0, 0, 0, 4, null, null)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_front_page_with_long_names_still_fits_one_page()
    {
        var data = TestData.Executive();
        var name = string.Join(' ', Enumerable.Repeat("Longname", 40));
        var warnings = Enumerable.Repeat("A change to Example Gateway Appliance 11.3 takes 270 days' notice. Asked for today, that is 2027-09-20, after the due date of 2027-01-15.", 3).ToList();
        data = data with
        {
            Exposure = [.. data.Exposure.Select(e => e with { SubjectName = e.SubjectName + " " + name })],
            Schedule = new ScheduleDto([.. new[] { "tls", "keyEstablishment", "signature", "serviceClosure", "other" }.SelectMany(t => data.Schedule.Milestones.Select(m => m with { Track = t, Title = name, Warnings = warnings }))], []),
            Capability = data.Capability with { Conflicting = 1, Total = 5 },
            Coverage = data.Coverage with { Unseen = 1 },
            Synthetic = false,
        };
        var pdf = Parsed.Read(PdfReportWriter.Write(Executive(data)));
        Assert.Contains("What this report cannot tell", PageText(pdf, 0), StringComparison.Ordinal);
        Assert.Contains("How much COVE can see", PageText(pdf, 1), StringComparison.Ordinal);
    }

    [Fact]
    public void A_rate_over_things_that_reported_nothing_is_not_known()
    {
        var data = TestData.Executive();
        var untested = data.Capability with { Offered = 0, Negative = 0, Conflicting = 0, Untested = 4, OfferedRate = Rate.Of(0, 4) };
        var unread = data.Readiness with { ObservedPqKeySelection = new KeySelectionCounts(0, 0, 0, 9, 9, Rate.Of(0, 9)), ConfirmedPqKeyEstablishment = new ConfirmedCounts(0, 0, 0, 7, 7, Rate.Of(0, 7), 2, 0) };
        data = data with { Capability = untested, Readiness = unread, Certificates = [TestData.Certificate(1, "unknown", "unknown")] };
        var text = Parsed.Read(PdfReportWriter.Write(Executive(data))).Text();
        foreach (var expected in new[] { "none of the 4 server addresses has a current test", "Not known (0 of 4 reported)", "Not known (0 of 9 reported)", "Not known (0 of 7 reported)", "Not known (0 of 10 reported)", "Not known (0 of 1 reported)" })
            Assert.Contains(expected, text, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\b0\.0%", text);
        var single = Parsed.Read(PdfReportWriter.Write(Executive(data with { Capability = untested with { Untested = 1, Total = 1, OfferedRate = Rate.Of(0, 1) } }))).Text();
        Assert.Contains("the only server address has no current test", single, StringComparison.Ordinal);
        // A real zero stays a zero: tests ran and every one said no.
        var none = Parsed.Read(PdfReportWriter.Write(Executive(data with { Capability = untested with { Negative = 4, Untested = 0 } }))).Text();
        Assert.Contains("0.0% (0 of 4)", none, StringComparison.Ordinal);
        Assert.Contains("0 of 4 server addresses accept", none, StringComparison.Ordinal);
        // Reported, but in words COVE does not know: still not a zero, and not "nothing reported".
        var strange = Parsed.Read(PdfReportWriter.Write(Executive(data with { Authentication = new AuthenticationCounts(10, 0, 0, 10) }))).Text();
        Assert.Contains("Not known (10 of 10 reported, none recognized)", strange, StringComparison.Ordinal);
    }

    private static string Goals(params GoalDto[] goals) => Parsed.Read(PdfReportWriter.Write(Executive(TestData.Executive() with { Goals = goals }))).Text();

    [Fact]
    public void Goals_give_the_count_the_date_and_whether_they_are_met()
    {
        var rule = TestData.Goal(3, "Clients meet the rule", 0) with { Measure = "rule", Rule = new(null, null, "TLS 1.3 only", false), Progress = new(0, 0, 4, false, false) };
        var text = Goals(TestData.Goal(1, "Later", 200, done: 14, notDone: 0, notKnown: 0), TestData.Goal(2, "Payments", 12), rule, TestData.Goal(4, "Portal", -1) with { LeftOut = new(1, 0, 0, 2) });
        foreach (var expected in new[] { "9 of 14 server addresses quantum-safe", "14 of 14 server addresses quantum-safe", "12 days left", "2026-12-15", "Due today", "1 day over", "Not known: the rule is no longer active.", "Rule: TLS 1.3 only", "Yes",
            "1 chosen system no longer in the inventory", "2 chosen systems have no known server address" })
            Assert.Contains(expected, Regex.Replace(text, @"\s+", " "), StringComparison.Ordinal);
        // The one that is past its date leads, and the one that is met comes last.
        int At(string name) => text.IndexOf(name, StringComparison.Ordinal);
        Assert.True(At("Portal") < At("Clients") && At("Clients") < At("Payments") && At("Payments") < At("Later"));
        Assert.DoesNotContain("more on the Plan page", text, StringComparison.Ordinal);
        // Equal data gives equal bytes.
        byte[] Bytes() => PdfReportWriter.Write(Executive(TestData.Executive() with { Goals = [TestData.Goal(1, "Payments", 12)] }));
        Assert.Equal(Bytes(), Bytes());
    }

    [Fact]
    public void Goals_have_no_section_without_a_goal_and_one_sentence_for_an_earlier_day()
    {
        Assert.DoesNotContain(ReportBuilders.Executive(TestData.Executive()), s => s.Title == "Goals");
        var past = ReportBuilders.Executive(TestData.Executive() with { Goals = null });
        Assert.Equal("goalsNotShown", Assert.Single(past, s => s.Title == "Goals").Key);
        var text = Parsed.Read(PdfReportWriter.Write(Executive(TestData.Executive() with { Goals = null }))).Text();
        Assert.Contains("the progress of goals is not kept for past days", Regex.Replace(text, @"\s+", " "), StringComparison.Ordinal);
        Assert.DoesNotContain("quantum-safe by when", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Goals_past_the_fifth_are_counted_and_not_listed()
    {
        var text = Regex.Replace(Goals([.. Enumerable.Range(1, 7).Reverse().Select(i => TestData.Goal(i, "Goal-" + i, i))]), @"\s+", " ");
        Assert.Contains("Goal-5", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Goal-6", text, StringComparison.Ordinal);
        Assert.Contains("2 more are on the Plan page", text, StringComparison.Ordinal);
        Assert.Contains("1 more is on the Plan page", Regex.Replace(Goals([.. Enumerable.Range(1, 6).Select(i => TestData.Goal(i, "Goal-" + i, i))]), @"\s+", " "), StringComparison.Ordinal);
    }

    [Fact]
    public void Goals_never_name_a_chosen_system_in_any_format()
    {
        // Even when the goal was read with the names, none of them reaches a file.
        var goal = TestData.Goal(1, "Payments", 12) with { WholeSite = false, SystemCount = 3, Systems = [new(TestData.Id(801), "Secret Ledger", "counted"), new(TestData.Id(802), "Quiet Vault", "removed"), new(TestData.Id(803), "Lab", "excluded")], LeftOut = new(1, 1, 0, 0) };
        var document = Executive(TestData.Executive() with { Goals = [goal] });
        foreach (var bytes in new[] { PdfReportWriter.Write(document), JsonReportWriter.Write(document) })
        {
            var raw = Encoding.UTF8.GetString(bytes);
            Assert.DoesNotContain("Ledger", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Vault", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(TestData.Id(801).ToString(), raw, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("3 chosen systems", raw + Shown(bytes), StringComparison.Ordinal);
        }
        static string Shown(byte[] bytes) => bytes[0] == '%' ? Regex.Replace(Parsed.Read(bytes).Text(), @"\s+", " ") : "";
    }

    [Fact]
    public void Reports_for_people_hold_no_internal_names_and_no_seconds()
    {
        ReportDocument[] documents = [Executive(TestData.Executive()), new(TestData.Metadata(ReportKinds.BaselineComparison, "pdf"), ReportBuilders.Baseline(TestData.Comparison()), null), new(TestData.Metadata(ReportKinds.MigrationPlan, "pdf"), MigrationPlanReport.Build(MigrationPlanTests.Data()), null)];
        foreach (var document in documents)
        {
            var text = Parsed.Read(PdfReportWriter.Write(document)).Text();
            Assert.DoesNotMatch(@"\b(handshakeAuthentication|keyEstablishment|neverRun|protectUntil|replacementLeadDays|true|false)\b|[Ii]n-scope flow|T\d\d:\d\d|\d\d:\d\d:\d\d", text);
            Assert.Contains("2026-12-02 01:00 UTC", text, StringComparison.Ordinal);
            // The sources come last, behind everything else, as a table.
            Assert.True(text.LastIndexOf("Appendix: data sources", StringComparison.Ordinal) > text.LastIndexOf("About this report", StringComparison.Ordinal));
            Assert.Contains("Sample files only", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Table_headings_never_break_inside_a_word()
    {
        IEnumerable<ReportSection> sections = [.. ReportBuilders.Executive(TestData.Executive()), .. ReportBuilders.Baseline(TestData.Comparison()), .. MigrationPlanReport.Build(MigrationPlanTests.Data())];
        foreach (var table in sections.OfType<TableSection>().Where(t => t.Rows.Count > 0))
        {
            // Cells with long unbroken words are what used to squeeze the headings.
            var columns = table.Columns.Where(c => !c.Below).ToList();
            var headers = columns.Select(c => c.Header).ToArray();
            var (size, widths) = PdfReportWriter.Columns([.. columns.Select(c => c.Weight)], [[.. headers.Select(_ => new string('W', 60))]], headers, 3);
            Assert.InRange(size, 6.5, 8.5);
            Assert.True(widths.Sum() <= 499.01, table.Key);
            for (var i = 0; i < headers.Length; i++)
                Assert.True(headers[i].Split(' ').SequenceEqual(PdfCanvas.Wrap(headers[i], PdfFont.Bold, size, widths[i] - 6).SelectMany(l => l.Split(' '))), table.Key + ": " + headers[i]);
        }
    }

    [Fact]
    public void Long_text_is_printed_whole_under_its_row_and_no_heading_ends_a_page()
    {
        var reason = string.Join(' ', Enumerable.Repeat("Asked for today, that is 2027-09-20.", 30));
        var rows = Enumerable.Range(0, 12).Select(i => new object?[] { "row " + i, i % 2 == 0 ? new[] { reason, "end of " + i } : [] }).ToList();
        var pdf = Parsed.Read(PdfReportWriter.Write(new ReportDocument(TestData.Metadata(ReportKinds.MigrationPlan, "pdf"), [new TableSection("t", "Steps", null, [new("a", "Step"), new("b", "Date conflicts", Below: true)], rows, 12)], null)));
        for (var i = 0; i < 12; i += 2) Assert.Contains("end of " + i, pdf.Text(), StringComparison.Ordinal);
        Assert.DoesNotContain("more text not shown", pdf.Text(), StringComparison.Ordinal);
        Assert.Equal(6, Regex.Matches(pdf.Text(), "Date conflicts: ").Count);
        foreach (var page in pdf.Pages.Where(p => p.Contains("(Step) Tj", StringComparison.Ordinal))) Assert.Matches(@"\(Step\) Tj[\s\S]*\(row \d+\) Tj", page);
    }

    [Fact]
    public void A_path_arrow_prints_as_a_word()
    {
        var text = Parsed.Read(PdfReportWriter.Write(new ReportDocument(TestData.Metadata(ReportKinds.MigrationPlan, "pdf"), [new TableSection("t", "Paths", null, [new("a", "Path")], [["Clients → gateway"]], 1)], null))).Text();
        Assert.Contains("Clients to gateway", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Text_cannot_leave_its_string_or_add_operators()
    {
        const string hostile = "x) Tj ET /JS (app.alert\\(1\\)) \u0007 é € \u4E2D";
        var document = new ReportDocument(TestData.Metadata(ReportKinds.ExecutiveReadiness, "pdf"), [new MetricSection("m", "Metrics", null, [new("a", "Label", hostile)])], null);
        var pdf = Parsed.Read(PdfReportWriter.Write(document));
        Assert.Contains("x\\) Tj ET /JS \\(app.alert\\\\\\(1\\\\\\)\\)", pdf.Raw, StringComparison.Ordinal);
        Assert.Contains("\\351 \\200 ?", pdf.Raw, StringComparison.Ordinal);
        Assert.All(pdf.Raw, c => Assert.True(c is '\n' or (>= ' ' and <= '~')));
    }

    [Fact]
    public void Long_tables_continue_on_new_pages_inside_the_margins()
    {
        var rows = Enumerable.Range(0, 200).Select(i => new object?[] { "row " + i, new string('W', 60) }).ToList();
        var document = new ReportDocument(TestData.Metadata(ReportKinds.BaselineComparison, "pdf"), [new TableSection("t", "Table", null, [new("a", "First"), new("b", "Second")], rows, 200)], null);
        var pdf = Parsed.Read(PdfReportWriter.Write(document));
        Assert.True(pdf.Pages.Count > 3);
        Assert.Contains("row 199", pdf.Text(), StringComparison.Ordinal);
        Assert.Contains("(First) Tj", pdf.Pages[2], StringComparison.Ordinal);
        foreach (Match m in Regex.Matches(string.Concat(pdf.Pages), @"([\d.]+) ([\d.]+) Td"))
        {
            Assert.InRange(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), 40, 560);
            Assert.InRange(double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), 25, 815);
        }
    }

    [Fact]
    public void Comparison_reports_each_kind_of_change_separately()
    {
        var sections = ReportBuilders.Baseline(TestData.Comparison());
        Assert.Equal(["snapshots", "coverageChange", "policyChange", "populationChange", "observationChange", "segments"], sections.Select(s => s.Key));
        var coverage = (TableSection)sections[1];
        Assert.Equal(["gained", "lost"], coverage.Rows.Select(r => (string)r[2]!).Order(StringComparer.Ordinal));
        Assert.Equal(new object?[] { "fictional-pq", 1, 2, "changed" }, ((TableSection)sections[2]).Rows[0]);
        Assert.Equal([1, 3, 9], ((MetricSection)sections[3]).Metrics.Select(m => (int)m.Value!));
        Assert.Equal([2, 1, 2], ((MetricSection)sections[4]).Metrics.Select(m => (int)m.Value!));
        var text = Parsed.Read(PdfReportWriter.Write(new ReportDocument(TestData.Metadata(ReportKinds.BaselineComparison, "pdf"), sections, null))).Text();
        Assert.Contains("Gained and lost coverage", text, StringComparison.Ordinal);
        // An aggregate report names no individual flow.
        Assert.DoesNotContain(TestData.Id(501).ToString(), text, StringComparison.Ordinal);
    }
}
