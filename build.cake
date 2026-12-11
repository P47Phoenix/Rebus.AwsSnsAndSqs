#tool dotnet:?package=dotnet-reportgenerator-globaltool&version=5.6.3

//////////////////////////////////////////////////////////////////////
// ARGUMENTS
//////////////////////////////////////////////////////////////////////

var target = Argument("target", "Default");
var configuration = Argument("Configuration", "Release");

var buildNumber = EnvironmentVariable("CI_PIPELINE_IID");
var isProtected = EnvironmentVariable("CI_COMMIT_REF_PROTECTED");
var nugetApiKey = EnvironmentVariable("NUGET_API_KEY");
var branch = EnvironmentVariable("CI_COMMIT_BRANCH");

// Perf: seconds each message size is published for. CI uses 30 on PRs (quick pass) and 300 on master (full load test).
var perfDuration = Argument("perf-duration", 30);
var perfSizes = Argument("perf-sizes", "4,16,32,64,128");
// 0 = publish unbounded (the original load test, for real AWS). CI passes 1000: LocalStack delivers SNS->SQS far slower
// than it accepts publishes, and an unbounded backlog from one size would starve every later size.
var perfMaxInFlight = Argument("perf-max-in-flight", 0);

// Report: what the footer and tag message name. CI passes the build job's version; the release backfill passes old ones.
var reportVersion = Argument("report-version", "");
var reportCommit = Argument("report-commit", EnvironmentVariable("GITHUB_SHA") ?? "");
var reportRunUrl = Argument("report-run-url",
    string.IsNullOrEmpty(EnvironmentVariable("GITHUB_RUN_ID"))
        ? ""
        : $"{EnvironmentVariable("GITHUB_SERVER_URL")}/{EnvironmentVariable("GITHUB_REPOSITORY")}/actions/runs/{EnvironmentVariable("GITHUB_RUN_ID")}");

//////////////////////////////////////////////////////////////////////
// PREPARATION
//////////////////////////////////////////////////////////////////////

var outputDir = Directory("./nupkgs");  // The output directory the build artefacts saved too
var testResultsDir = Directory("./test-results");
// Unit tier output: a sibling of test-results, so the Report trx/cobertura globs never see it
var testResultsUnitDir = Directory("./test-results-unit");
var coverageSettings = File("./coverage.runsettings");
var reportsDir = Directory("./reports");
var perfProject = "./Rebus.AwsSnsAndSqsPerformanceTest/Rebus.AwsSnsAndSqsPerformanceTest.csproj";
var solution = "./Rebus.AwsSnsAndSqs.sln";
var projectToPackage = "./Rebus.AwsSnsAndSqs/Rebus.AwsSnsAndSqs.csproj";
var testProject = "./Rebus.AwsSnsAndSqsTests/Rebus.AwsSnsAndSqsTests.csproj";
var packageName = "Rebus.AwsSnsAndSqs";
string packageVersion = null;

//////////////////////////////////////////////////////////////////////
// TASKS
//////////////////////////////////////////////////////////////////////

Task("Setup")
    .Does(() =>
    {
        if(string.IsNullOrWhiteSpace(branch))
        {
            Information("Setup for local build");
            buildNumber = "1";
            isProtected = "False";
            nugetApiKey = "Not for your eyes";
            branch = "local";
        }

        if(branch.Equals("master", StringComparison.InvariantCultureIgnoreCase))
        {
            packageVersion  = $"8.2.{buildNumber}";
        }
        else
        {
            // SemVer prerelease labels allow only [0-9A-Za-z-] (e.g. PR refs look like "12/merge")
            var cleanBranchName = System.Text.RegularExpressions.Regex.Replace(branch, "[^0-9A-Za-z-]", "-");
            packageVersion  = $"8.2.{buildNumber}-{cleanBranchName}";
        }

        Information($"Package version {packageVersion}");

        // lets later workflow jobs (report, release) use the same version as the package
        var githubOutput = EnvironmentVariable("GITHUB_OUTPUT");
        if(!string.IsNullOrEmpty(githubOutput))
        {
            System.IO.File.AppendAllText(githubOutput, $"version={packageVersion}\n");
        }
    });

Task("Clean")
    .IsDependentOn("Setup")
    .Does(() =>
{
    CleanDirectory(outputDir);
    CleanDirectory(testResultsDir);
    CleanDirectory(testResultsUnitDir);

    DotNetClean(solution, new DotNetCleanSettings()
    {
        Configuration = configuration
    });
});

Task("Build")
    .IsDependentOn("Clean")
    .Does(() =>
{
    DotNetBuild(solution, new DotNetBuildSettings()
    {
        Configuration = configuration,
        MSBuildSettings = new DotNetMSBuildSettings().SetVersion(packageVersion)
    });
});

// 1) Unit tier (Category=Unit): runs first, so it fails fast without waiting for LocalStack. It runs in its own
//    process with the AWS variables REMOVED (not emptied) from that process's environment, so no unit test can reach
//    LocalStack/AWS or pick up the job's dummy credentials. System.Diagnostics.Process instead of DotNetTest because
//    ProcessStartInfo.Environment.Remove really deletes an inherited variable; same code path on every OS.
// 2) Full run (integration tests: need SQS/SNS. CI runs LocalStack and sets AWS_ENDPOINT_URL; locally see
//    CONTRIBUTE.md). Excludes Category=ProcessEnv: tests that mutate the process environment run in the unit tier only.
Task("Test")
    .IsDependentOn("Build")
    .Does(() =>
{
    var dotnetHost = EnvironmentVariable("DOTNET_HOST_PATH");
    var startInfo = new System.Diagnostics.ProcessStartInfo
    {
        FileName = string.IsNullOrEmpty(dotnetHost) ? "dotnet" : dotnetHost,
        UseShellExecute = false,
        WorkingDirectory = MakeAbsolute(Directory(".")).FullPath
    };
    // literal ArgumentList elements: no shell, so no quoting anywhere
    foreach(var arg in new[] {
        "test", testProject, "-c", configuration, "--no-build",
        "--filter", "Category=Unit",
        "--settings", "coverage.runsettings",
        "--collect:XPlat Code Coverage",
        "--results-directory", "./test-results-unit",
        "--logger", "trx;LogFileName=test-results-unit.trx",
        "--logger", "console;verbosity=normal" })
    {
        startInfo.ArgumentList.Add(arg);
    }
    var removedAwsVariables = new[] { "AWS_ENDPOINT_URL", "AWS_ACCESS_KEY_ID", "AWS_SECRET_ACCESS_KEY", "AWS_PROFILE" };
    foreach(var name in removedAwsVariables)
    {
        startInfo.Environment.Remove(name);
    }
    startInfo.Environment["AWS_EC2_METADATA_DISABLED"] = "true";

    Information($"Unit tier: {startInfo.FileName} {string.Join(" ", startInfo.ArgumentList)}");
    using(var process = System.Diagnostics.Process.Start(startInfo))
    {
        process.WaitForExit();
        if(process.ExitCode != 0)
        {
            throw new CakeException($"Unit tier (Category=Unit) failed with exit code {process.ExitCode}; see {testResultsUnitDir}/test-results-unit.trx");
        }
    }

    DotNetTest(testProject, new DotNetTestSettings()
    {
        Configuration = configuration,
        NoBuild = true,
        ResultsDirectory = testResultsDir,
        Settings = coverageSettings,
        Filter = "Category!=ProcessEnv",
        Loggers = new[] { "trx;LogFileName=test-results.trx", "console;verbosity=normal" },
        Collectors = new[] { "XPlat Code Coverage" }
    });
});

// Informational (never fails the build): per-file line coverage of the full run and the unit tier, keyed by the
// repo-relative path that WP7's CoverageGate floors will use. Writes test-results-unit/coverage-per-file.md and
// appends it to the job summary. KeyOf runs in SOFT mode: an unresolvable file becomes an UNRESOLVED(...) row.
Task("CoverageTable")
    .IsDependentOn("Test")
    .Does(() =>
{
    try
    {
        var repoRoot = MakeAbsolute(Directory(".")).FullPath;
        Func<ConvertableDirectoryPath, Dictionary<string, Dictionary<int, long>>> collect = dir =>
        {
            var reports = GetFiles($"{dir}/**/coverage.cobertura.xml").Select(f => f.FullPath).ToList();
            Information($"CoverageTable: {dir}: {reports.Count(r => !r.Contains("/In/"))} cobertura file(s)");
            return CollectLineHits(reports, repoRoot, strict: false, log: message => Warning(message));
        };
        var full = collect(testResultsDir);
        var unit = collect(testResultsUnitDir);

        Func<Dictionary<string, Dictionary<int, long>>, string, string> cell = (hits, key) =>
        {
            if(!hits.TryGetValue(key, out var lines)) return "-";
            var c = FileCoverage(lines);
            return c.Total == 0 ? "n/a" : $"{c.Percent:0.0}% ({c.Covered}/{c.Total})";
        };
        var table = new System.Text.StringBuilder();
        table.AppendLine("### Coverage per file (line %, full run vs unit tier)");
        table.AppendLine();
        table.AppendLine("| file | full-run line% | unit-tier line% |");
        table.AppendLine("|---|---|---|");
        foreach(var key in full.Keys.Union(unit.Keys).OrderBy(k => k, StringComparer.Ordinal))
        {
            table.AppendLine($"| {key} | {cell(full, key)} | {cell(unit, key)} |");
        }

        EnsureDirectoryExists(testResultsUnitDir);
        var output = MakeAbsolute(testResultsUnitDir + File("coverage-per-file.md")).FullPath;
        System.IO.File.WriteAllText(output, table.ToString());
        Information(table.ToString());
        var stepSummary = EnvironmentVariable("GITHUB_STEP_SUMMARY");
        if(!string.IsNullOrEmpty(stepSummary))
        {
            System.IO.File.AppendAllText(stepSummary, table.ToString() + "\n");
        }
    }
    catch(Exception ex)
    {
        Warning($"CoverageTable is informational and did not complete: {ex}");
    }
});

Task("Pack")
    .IsDependentOn("CoverageTable")
    .Does(() =>
    {
        DotNetPack(projectToPackage, new DotNetPackSettings
        {
            Configuration = configuration,
            OutputDirectory = outputDir,
            NoBuild = true,
            IncludeSource = true,
            IncludeSymbols = true,
            SymbolPackageFormat = "snupkg",
            MSBuildSettings = new DotNetMSBuildSettings().WithProperty("PackageVersion", packageVersion)
        });
    });

// Throughput against SQS/SNS (LocalStack in CI). Not part of Pack: CI runs it as its own job.
// Depends on Setup only, so it never cleans test-results.
Task("Perf")
    .IsDependentOn("Setup")
    .Does(() =>
{
    EnsureDirectoryExists(reportsDir);
    var output = MakeAbsolute(reportsDir.Path.CombineWithFilePath("perf.md"));

    DotNetRun(perfProject,
        new ProcessArgumentBuilder()
            .Append("--duration").Append(perfDuration.ToString())
            .Append("--sizes").Append(perfSizes)
            .Append("--max-in-flight").Append(perfMaxInFlight.ToString())
            .Append("--output").AppendQuoted(output.FullPath)
            .Append("--no-wait"),
        new DotNetRunSettings { Configuration = configuration });
});

// Turns test-results/ (trx + cobertura) and reports/perf.md into reports/summary.md (PR comment, job summary,
// release notes) and reports/tag-message.txt (annotated tag). Each section is skipped when its input is missing.
// Depends on Setup only, so it never cleans the downloaded test-results.
Task("Report")
    .IsDependentOn("Setup")
    .Does(() =>
{
    EnsureDirectoryExists(reportsDir);
    var coverageDir = reportsDir + Directory("coverage");
    CleanDirectory(coverageDir);

    var version = string.IsNullOrWhiteSpace(reportVersion) ? packageVersion : reportVersion;
    var summary = new System.Text.StringBuilder();
    var tagLines = new List<string> { $"Rebus.AwsSnsAndSqs {version}" };

    summary.AppendLine($"## CI report: Rebus.AwsSnsAndSqs {version}");
    summary.AppendLine();

    // ---- Tests
    var trxFile = GetFiles($"{testResultsDir}/**/*.trx").FirstOrDefault();
    summary.AppendLine("### Tests");
    if(trxFile == null)
    {
        summary.AppendLine("_No test results (trx) found._");
        tagLines.Add("Tests: no results");
    }
    else
    {
        var tt = System.Xml.Linq.XNamespace.Get("http://microsoft.com/schemas/VisualStudio/TeamTest/2010");
        var trx = System.Xml.Linq.XDocument.Load(trxFile.FullPath);
        var counters = trx.Descendants(tt + "Counters").First();
        Func<string, int> count = name => int.Parse((string)counters.Attribute(name) ?? "0");
        var total = count("total");
        var passed = count("passed");
        var failed = count("failed") + count("error") + count("timeout") + count("aborted");
        var skipped = total - passed - failed;

        var times = trx.Descendants(tt + "Times").FirstOrDefault();
        var duration = times == null
            ? TimeSpan.Zero
            : DateTimeOffset.Parse((string)times.Attribute("finish")) - DateTimeOffset.Parse((string)times.Attribute("start"));

        summary.AppendLine($"{(failed == 0 ? "✅" : "❌")} **{passed} passed**, **{failed} failed**, {skipped} skipped, {total} total, in {duration.TotalSeconds:0}s");
        tagLines.Add($"Tests: {passed} passed, {failed} failed, {skipped} skipped ({total} total)");

        var failures = trx.Descendants(tt + "UnitTestResult")
            .Where(r => (string)r.Attribute("outcome") != "Passed" && (string)r.Attribute("outcome") != "NotExecuted")
            .ToList();
        const int maxFailures = 20;
        foreach(var failure in failures.Take(maxFailures))
        {
            var message = (string)failure.Descendants(tt + "Message").FirstOrDefault() ?? "(no message)";
            message = System.Net.WebUtility.HtmlEncode(message);
            if(message.Length > 500)
            {
                message = message.Substring(0, 500) + " …";
            }
            var testName = System.Net.WebUtility.HtmlEncode((string)failure.Attribute("testName") ?? "?");
            if(testName.Length > 300)
            {
                testName = testName.Substring(0, 300) + " …";
            }
            summary.AppendLine();
            summary.AppendLine($"<details><summary>❌ {testName}</summary>");
            summary.AppendLine();
            summary.AppendLine($"<pre>{message}</pre>");
            summary.AppendLine("</details>");
        }
        if(failures.Count > maxFailures)
        {
            summary.AppendLine();
            summary.AppendLine($"_…and {failures.Count - maxFailures} more failures; see the trx._");
        }
    }
    summary.AppendLine();

    // ---- Coverage
    // the trx logger also copies each attachment into <run>/In/<machine>/: skip those duplicates
    var coberturaFiles = GetFiles($"{testResultsDir}/**/coverage.cobertura.xml").Where(f => !f.FullPath.Contains("/In/")).ToList();
    summary.AppendLine("### Coverage");
    if(!coberturaFiles.Any())
    {
        summary.AppendLine("_No coverage (cobertura) found._");
        tagLines.Add("Coverage: no results");
    }
    else
    {
        ReportGenerator(coberturaFiles, coverageDir, new ReportGeneratorSettings
        {
            ReportTypes = new[] { ReportGeneratorReportType.Html, ReportGeneratorReportType.MarkdownSummaryGithub, ReportGeneratorReportType.Cobertura },
            // second line of defence for the coverage.runsettings scope
            AssemblyFilters = new[] { "+Rebus.AwsSnsAndSqs", "+Rebus.NewRelicApi" },
            ArgumentCustomization = args => args.Append("-filefilters:-*GlobalSuppressions.cs;-*VinEventMessage.cs")
        });

        var merged = System.Xml.Linq.XDocument.Load(MakeAbsolute(coverageDir + File("Cobertura.xml")).FullPath).Root;
        Func<string, double> rate = name => double.Parse((string)merged.Attribute(name) ?? "0", System.Globalization.CultureInfo.InvariantCulture) * 100;
        var lineRate = rate("line-rate");
        var branchRate = rate("branch-rate");
        summary.AppendLine($"**Line {lineRate:0.0}%**, **branch {branchRate:0.0}%**");
        tagLines.Add($"Coverage: line {lineRate:0.0}%, branch {branchRate:0.0}%");

        var githubSummary = MakeAbsolute(coverageDir + File("SummaryGithub.md"));
        if(FileExists(githubSummary))
        {
            var details = System.IO.File.ReadAllText(githubSummary.FullPath);
            // the "Summary" block repeats the headline numbers; keep the per-assembly/class "Coverage" block
            var coverageStart = System.Text.RegularExpressions.Regex.Match(details, "^#+ Coverage", System.Text.RegularExpressions.RegexOptions.Multiline);
            if(coverageStart.Success)
            {
                details = details.Substring(coverageStart.Index);
            }
            // keep the PR comment well under GitHub's 65536-character limit
            if(details.Length > 30000)
            {
                details = "_Per-class table too large for a comment; see the coverage HTML in the run's reports artifact._";
            }
            summary.AppendLine();
            summary.AppendLine("<details><summary>Coverage by assembly and class</summary>");
            summary.AppendLine();
            // ReportGenerator's own headings would compete with this report's
            summary.AppendLine(System.Text.RegularExpressions.Regex.Replace(details, "^#+", "####", System.Text.RegularExpressions.RegexOptions.Multiline));
            summary.AppendLine("</details>");
        }
    }
    summary.AppendLine();

    // ---- Performance / load test (written by the Perf task; absent when it failed, timed out or was not run)
    var perfFile = MakeAbsolute(reportsDir + File("perf.md"));
    if(!FileExists(perfFile))
    {
        summary.AppendLine("### Performance / load test");
        summary.AppendLine("_Failed or not run: no perf report was produced._");
        tagLines.Add("Performance / load test: failed or not run");
    }
    else
    {
        var lines = System.IO.File.ReadAllLines(perfFile.FullPath).Select(l => l.TrimStart('﻿')).ToList();
        var title = lines.FirstOrDefault(l => l.StartsWith("# "))?.Substring(2).Trim() ?? "Performance";
        summary.AppendLine($"### {title}");
        var notes = lines.Where(l => l.StartsWith("Run against") || l.StartsWith("Publishing paused")).ToList();
        foreach(var note in notes)
        {
            summary.AppendLine($"_{note}_");
            summary.AppendLine();
        }
        var table = lines.Where(l => l.Contains(" | ")).ToList();
        foreach(var line in table)
        {
            summary.AppendLine(line);
        }

        // one-liner for the tag: "<size> KB <publish>/<receive>" per row
        var rows = table.Skip(2)
            .Select(l => l.Split('|').Select(c => c.Trim()).ToArray())
            .Where(c => c.Length >= 6)
            .Select(c => $"{System.Text.RegularExpressions.Regex.Match(c[0], @"\d+").Value} KB {c[2]}/{c[5]}");
        tagLines.Add($"{title}, publish/receive msg/s: {string.Join("; ", rows)}");
    }
    summary.AppendLine();

    // ---- Footer
    var footer = new List<string> { $"Version `{version}`" };
    if(!string.IsNullOrWhiteSpace(reportCommit))
    {
        footer.Add($"commit `{reportCommit.Substring(0, Math.Min(7, reportCommit.Length))}`");
    }
    if(!string.IsNullOrWhiteSpace(reportRunUrl))
    {
        footer.Add($"[CI run]({reportRunUrl})");
        tagLines.Add($"CI run: {reportRunUrl}");
    }
    summary.AppendLine("---");
    summary.AppendLine($"<sub>{string.Join(" · ", footer)}</sub>");

    System.IO.File.WriteAllText(MakeAbsolute(reportsDir + File("summary.md")).FullPath, summary.ToString());
    System.IO.File.WriteAllText(MakeAbsolute(reportsDir + File("tag-message.txt")).FullPath, string.Join("\n", tagLines) + "\n");
    Information($"Wrote {reportsDir}/summary.md and {reportsDir}/tag-message.txt");
});

Task("Push")
    .IsDependentOn("Pack")
    .Does(() =>
    {
        if(isProtected.Equals(bool.TrueString, StringComparison.InvariantCultureIgnoreCase))
        {
            Information("In protected branch");
            DotNetNuGetPush($"{outputDir}/{packageName}.{packageVersion}.nupkg", new DotNetNuGetPushSettings {
                Source = "https://api.nuget.org/v3/index.json",
                ApiKey = nugetApiKey,
                SkipDuplicate = true
            });
        }
        else
        {
            Warning("Branch is not protect. Package will not be pushed to nuget");
        }
    });

//////////////////////////////////////////////////////////////////////
// COVERAGE HELPERS (issue #27 section 5; CoverageTable uses SOFT mode, WP7's CoverageGate STRICT mode)
//////////////////////////////////////////////////////////////////////

// Cobertura class filename -> repo-relative key, e.g. "Rebus.AwsSnsAndSqs/RebusAmazon/Extensions/TransportMessageExtensions.cs".
// A rooted filename is used as is; a relative one is resolved against the <sources> of ITS OWN report and must match
// exactly one existing file. Returns null for a file outside the repo (caller logs and excludes it).
// Throws InvalidOperationException when the filename cannot be resolved.
static string KeyOf(string filename, IReadOnlyList<string> sources, string repoRoot, string report)
{
    var comparison = System.OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    string fullPath;
    if(System.IO.Path.IsPathRooted(filename))
    {
        fullPath = filename;
    }
    else
    {
        var candidates = sources
            .Select(source => System.IO.Path.GetFullPath(System.IO.Path.Combine(source, filename)).Replace('\\', '/'))
            .Where(System.IO.File.Exists)
            .Distinct(System.OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToList();
        if(candidates.Count != 1)
        {
            throw new InvalidOperationException(
                $"Cannot resolve coverage filename '{filename}' in {report}: {candidates.Count} existing candidates for sources [{string.Join("; ", sources)}]");
        }
        fullPath = candidates[0];
    }
    fullPath = fullPath.Replace('\\', '/');
    var prefix = repoRoot.Replace('\\', '/').TrimEnd('/') + "/";
    return fullPath.StartsWith(prefix, comparison) ? fullPath.Substring(prefix.Length) : null;
}

// Reads Cobertura reports (skipping the trx logger's <run>/In/<machine>/ copies) into key -> line -> max hits.
// Class-level <lines> only (not <methods>); a line counts as covered when ANY class of the file hit it, which
// folds async/nested compiler-generated classes into their source file.
// strict: an unresolvable filename throws. Soft: it is logged and kept as an "UNRESOLVED(<filename>; <sources>)" key.
static Dictionary<string, Dictionary<int, long>> CollectLineHits(IEnumerable<string> reportPaths, string repoRoot, bool strict, Action<string> log)
{
    var result = new Dictionary<string, Dictionary<int, long>>(StringComparer.Ordinal);
    foreach(var report in reportPaths.Where(p => !p.Replace('\\', '/').Contains("/In/")))
    {
        var root = System.Xml.Linq.XDocument.Load(report).Root;
        var sources = root.Elements("sources").SelectMany(s => s.Elements("source")).Select(s => s.Value).ToList();
        foreach(var cls in root.Descendants("class"))
        {
            var filename = (string)cls.Attribute("filename") ?? "";
            string key;
            try
            {
                key = KeyOf(filename, sources, repoRoot, report);
            }
            catch(InvalidOperationException ex) when (!strict)
            {
                log(ex.Message);
                key = $"UNRESOLVED({filename}; {string.Join("; ", sources)})";
            }
            if(key == null)
            {
                log($"Excluded (outside the repository): '{filename}' in {report}");
                continue;
            }
            if(!result.TryGetValue(key, out var lines))
            {
                result[key] = lines = new Dictionary<int, long>();
            }
            foreach(var line in cls.Elements("lines").SelectMany(l => l.Elements("line")))
            {
                var number = (int)line.Attribute("number");
                var hits = (long)line.Attribute("hits");
                lines[number] = lines.TryGetValue(number, out var seen) ? Math.Max(seen, hits) : hits;
            }
        }
    }
    return result;
}

// line% of one file = covered lines / distinct lines
static (int Covered, int Total, double Percent) FileCoverage(Dictionary<int, long> lines)
{
    var covered = lines.Values.Count(hits => hits > 0);
    return (covered, lines.Count, lines.Count == 0 ? 0 : 100.0 * covered / lines.Count);
}

//////////////////////////////////////////////////////////////////////
// TASK TARGETS
//////////////////////////////////////////////////////////////////////

Task("Default")
    .IsDependentOn("Push");

//////////////////////////////////////////////////////////////////////
// EXECUTION
//////////////////////////////////////////////////////////////////////

RunTarget(target);
