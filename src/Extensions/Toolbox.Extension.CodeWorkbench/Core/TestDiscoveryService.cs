using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Toolbox.Extension.CodeWorkbench.Core;

/// <summary>
/// Safe static test discovery (ZERO import/code execution) for C# xUnit/NUnit/MSTest and
/// Python <c>unittest</c>, plus targeted test execution (<c>dotnet test --filter</c> and
/// <c>python -m unittest</c>) with timeout, tree cancellation, and run-to-run delta comparison.
/// </summary>
public sealed class TestDiscoveryService : IDisposable
{
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", ".git", ".vs", ".idea", "node_modules", "__pycache__",
        ".venv", "venv", "env", "artifacts", "packages", "TestResults", ".pytest_cache"
    };

    private static readonly Regex CSharpNamespaceRegex = new(
        @"^\s*namespace\s+(?<ns>[A-Za-z_][A-Za-z0-9_.]*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex CSharpClassRegex = new(
        @"^\s*(?:public|internal|private|protected|sealed|static|abstract|partial|\s)*\bclass\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex CSharpTestAttrRegex = new(
        @"\[(?:(?:Xunit|NUnit\.Framework|Microsoft\.VisualStudio\.TestTools\.UnitTesting)\.)?(?<attr>Fact|Theory|Test|TestCase|TestCaseSource|TestMethod|DataTestMethod)(?:\s*\(|\s*\])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex CSharpMethodRegex = new(
        @"^\s*(?:public|internal|private|protected|static|async|virtual|override|sealed|new|\s)+(?:[A-Za-z_][A-Za-z0-9_<>,.\[\]\?\s]*?)\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*(?:<[^>]+>)?\s*\(",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex PythonTestClassRegex = new(
        @"^(?<indent>[ \t]*)class\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\((?<bases>[^)]*)\)\s*:",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex PythonTestDefRegex = new(
        @"^(?<indent>[ \t]*)(?:async\s+)?def\s+(?<name>test_[A-Za-z0-9_]*)\s*\(",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex PythonResultLineRegex = new(
        @"^(?<method>test_[A-Za-z0-9_]*)\s+\((?<suite>[^)]+)\)(?:\s+.*?)?\s+\.\.\.\s+(?<outcome>ok|FAIL|ERROR|skipped|expected failure|unexpected success)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly object _gate = new();
    private readonly Dictionary<string, TestRunStatus> _previousStatuses = new(StringComparer.Ordinal);
    private Process? _activeProcess;
    private CancellationTokenSource? _activeCts;
    private bool _disposed;

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _activeProcess is not null;
            }
        }
    }

    public void CancelActiveRun()
    {
        Process? proc;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            proc = _activeProcess;
            cts = _activeCts;
        }

        try { cts?.Cancel(); } catch { }
        TryKillProcessTree(proc);
    }

    /// <summary>
    /// Performs instant, safe static discovery of C# xUnit/NUnit/MSTest and Python unittest tests.
    /// Executes zero external processes and imports zero user code.
    /// </summary>
    public IReadOnlyList<DiscoveredTestItem> DiscoverTests(string rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory) || !Directory.Exists(rootDirectory))
        {
            return Array.Empty<DiscoveredTestItem>();
        }

        string fullRoot = Path.GetFullPath(rootDirectory);
        var discovered = new List<DiscoveredTestItem>();
        var csprojCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        foreach (string file in EnumerateSourceFilesSafe(fullRoot))
        {
            string ext = Path.GetExtension(file);
            if (ext.Equals(".cs", StringComparison.OrdinalIgnoreCase))
            {
                DiscoverCSharpFile(file, fullRoot, csprojCache, discovered);
            }
            else if (ext.Equals(".py", StringComparison.OrdinalIgnoreCase))
            {
                DiscoverPythonFile(file, fullRoot, discovered);
            }
        }

        // Preserve any previous run status for matching test IDs
        foreach (DiscoveredTestItem item in discovered)
        {
            if (_previousStatuses.TryGetValue(item.Id, out TestRunStatus prior))
            {
                item.LastStatus = prior;
            }
        }

        return discovered
            .OrderBy(t => t.Runner)
            .ThenBy(t => t.Suite, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.LineNumber)
            .ToList();
    }

    /// <summary>
    /// Runs the specified discovered tests via <c>dotnet test --filter</c> and/or <c>python -m unittest</c>,
    /// updating each item's status, duration, and failure output in place and returning run-to-run delta stats.
    /// </summary>
    public async Task<TestRunSummary> RunTestsAsync(
        IReadOnlyList<DiscoveredTestItem> tests,
        string rootDirectory,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(TestDiscoveryService));
        }

        CancelActiveRun();

        if (tests.Count == 0)
        {
            return new TestRunSummary(
                Success: true,
                Cancelled: false,
                TotalRun: 0,
                Passed: 0,
                Failed: 0,
                Skipped: 0,
                TotalDurationMs: 0,
                RawOutput: "No tests selected to run.",
                Delta: new TestRunDelta(0, 0, 0, 0, 0));
        }

        var priorMap = new Dictionary<string, TestRunStatus>(StringComparer.Ordinal);
        foreach (DiscoveredTestItem t in tests)
        {
            priorMap[t.Id] = _previousStatuses.TryGetValue(t.Id, out TestRunStatus prev) ? prev : t.LastStatus;
        }

        var sw = Stopwatch.StartNew();
        var rawOutput = new StringBuilder();
        bool cancelled = false;
        TimeSpan effectiveTimeout = timeout ?? TimeSpan.FromSeconds(120);

        using var timeoutCts = new CancellationTokenSource(effectiveTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        lock (_gate)
        {
            _activeCts = linkedCts;
        }

        try
        {
            // 1. Run .NET tests grouped by enclosing .csproj
            List<DiscoveredTestItem> dotNetTests = tests.Where(t => t.Runner == TestRunnerKind.DotNet).ToList();
            if (dotNetTests.Count > 0)
            {
                foreach (IGrouping<string, DiscoveredTestItem> group in dotNetTests.GroupBy(t => t.ProjectPath ?? rootDirectory, StringComparer.OrdinalIgnoreCase))
                {
                    if (linkedCts.IsCancellationRequested)
                    {
                        cancelled = true;
                        break;
                    }

                    bool groupCancelled = await RunDotNetGroupAsync(group.Key, group.ToList(), rawOutput, linkedCts.Token);
                    if (groupCancelled)
                    {
                        cancelled = true;
                        break;
                    }
                }
            }

            // 2. Run Python unittest tests
            List<DiscoveredTestItem> pyTests = tests.Where(t => t.Runner == TestRunnerKind.PythonUnittest).ToList();
            if (!cancelled && pyTests.Count > 0)
            {
                bool pyCancelled = await RunPythonTestsAsync(rootDirectory, pyTests, rawOutput, linkedCts.Token);
                if (pyCancelled)
                {
                    cancelled = true;
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_activeCts, linkedCts)) _activeCts = null;
            }
        }

        sw.Stop();

        int passed = 0, failed = 0, skipped = 0;
        int newlyPassed = 0, newlyFailed = 0, regressions = 0, fixes = 0, unchanged = 0;

        foreach (DiscoveredTestItem test in tests)
        {
            switch (test.LastStatus)
            {
                case TestRunStatus.Passed: passed++; break;
                case TestRunStatus.Failed: failed++; break;
                case TestRunStatus.Skipped: skipped++; break;
            }

            TestRunStatus before = priorMap[test.Id];
            TestRunStatus after = test.LastStatus;

            if (before == after)
            {
                unchanged++;
            }
            else if (before == TestRunStatus.Passed && after == TestRunStatus.Failed)
            {
                regressions++;
                newlyFailed++;
            }
            else if (before == TestRunStatus.Failed && after == TestRunStatus.Passed)
            {
                fixes++;
                newlyPassed++;
            }
            else if (after == TestRunStatus.Passed)
            {
                newlyPassed++;
            }
            else if (after == TestRunStatus.Failed)
            {
                newlyFailed++;
            }

            _previousStatuses[test.Id] = after;
        }

        return new TestRunSummary(
            Success: !cancelled && failed == 0,
            Cancelled: cancelled,
            TotalRun: tests.Count,
            Passed: passed,
            Failed: failed,
            Skipped: skipped,
            TotalDurationMs: sw.Elapsed.TotalMilliseconds,
            RawOutput: rawOutput.ToString(),
            Delta: new TestRunDelta(newlyPassed, newlyFailed, regressions, fixes, unchanged));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelActiveRun();
    }

    private static IEnumerable<string> EnumerateSourceFilesSafe(string rootDir)
    {
        var pending = new Stack<string>();
        pending.Push(rootDir);

        while (pending.Count > 0)
        {
            string current = pending.Pop();
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(current);
            }
            catch
            {
                continue;
            }

            foreach (string file in files)
            {
                string ext = Path.GetExtension(file);
                if (ext.Equals(".cs", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".py", StringComparison.OrdinalIgnoreCase))
                {
                    yield return file;
                }
            }

            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(current);
            }
            catch
            {
                continue;
            }

            foreach (string subDir in subDirs)
            {
                string name = Path.GetFileName(subDir);
                if (!SkippedDirectories.Contains(name))
                {
                    pending.Push(subDir);
                }
            }
        }
    }

    private static void DiscoverCSharpFile(
        string filePath,
        string rootDirectory,
        Dictionary<string, string?> csprojCache,
        List<DiscoveredTestItem> output)
    {
        string[] lines;
        try
        {
            lines = File.ReadAllLines(filePath);
        }
        catch
        {
            return;
        }

        string currentNamespace = string.Empty;
        string currentClass = Path.GetFileNameWithoutExtension(filePath);
        string? pendingFramework = null;
        string? projectPath = null;
        bool inBlockComment = false;

        for (int i = 0; i < lines.Length; i++)
        {
            string cleaned = StripCSharpComments(lines[i], ref inBlockComment);
            string trimmed = cleaned.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                continue;
            }

            Match nsMatch = CSharpNamespaceRegex.Match(cleaned);
            if (nsMatch.Success)
            {
                currentNamespace = nsMatch.Groups["ns"].Value;
                continue;
            }

            Match classMatch = CSharpClassRegex.Match(cleaned);
            if (classMatch.Success)
            {
                currentClass = classMatch.Groups["name"].Value;
                pendingFramework = null;
                continue;
            }

            Match attrMatch = CSharpTestAttrRegex.Match(trimmed);
            if (attrMatch.Success)
            {
                string attr = attrMatch.Groups["attr"].Value;
                pendingFramework = attr switch
                {
                    "Fact" or "Theory" => "xUnit",
                    "Test" or "TestCase" or "TestCaseSource" => "NUnit",
                    _ => "MSTest"
                };
                continue;
            }

            if (pendingFramework is not null)
            {
                // Allow stacked attributes like [InlineData(...)], [Trait(...)], [Category(...)]
                if (trimmed.StartsWith('['))
                {
                    continue;
                }

                Match methodMatch = CSharpMethodRegex.Match(cleaned);
                if (methodMatch.Success)
                {
                    string methodName = methodMatch.Groups["name"].Value;
                    string suite = string.IsNullOrEmpty(currentNamespace)
                        ? currentClass
                        : $"{currentNamespace}.{currentClass}";
                    string id = $"{suite}.{methodName}";

                    projectPath ??= FindEnclosingCsproj(Path.GetDirectoryName(filePath) ?? rootDirectory, rootDirectory, csprojCache);

                    output.Add(new DiscoveredTestItem
                    {
                        Id = id,
                        Suite = suite,
                        Name = methodName,
                        Runner = TestRunnerKind.DotNet,
                        FilePath = filePath,
                        LineNumber = i + 1,
                        LastStatus = TestRunStatus.NotRun,
                        ProjectPath = projectPath,
                        FrameworkTag = pendingFramework
                    });
                    pendingFramework = null;
                }
                else if (trimmed.StartsWith('{') || trimmed.StartsWith('}') || trimmed.EndsWith(';'))
                {
                    // Not a method declaration; reset pending attribute state
                    pendingFramework = null;
                }
            }
        }
    }

    private static void DiscoverPythonFile(string filePath, string rootDirectory, List<DiscoveredTestItem> output)
    {
        string[] lines;
        try
        {
            lines = File.ReadAllLines(filePath);
        }
        catch
        {
            return;
        }

        string modulePath = ComputePythonModulePath(filePath, rootDirectory);
        string? activeClass = null;
        int activeClassIndent = -1;

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.TrimStart();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#'))
            {
                continue;
            }

            int indent = CountIndent(line);

            Match classMatch = PythonTestClassRegex.Match(line);
            if (classMatch.Success)
            {
                string className = classMatch.Groups["name"].Value;
                string bases = classMatch.Groups["bases"].Value;
                bool isTestCase =
                    bases.Contains("TestCase", StringComparison.Ordinal) ||
                    bases.Contains("IsolatedAsyncioTestCase", StringComparison.Ordinal) ||
                    (className.Contains("Test", StringComparison.OrdinalIgnoreCase) && bases.Contains("Test", StringComparison.Ordinal));

                if (isTestCase)
                {
                    activeClass = className;
                    activeClassIndent = indent;
                }
                else if (indent <= activeClassIndent)
                {
                    activeClass = null;
                    activeClassIndent = -1;
                }
                continue;
            }

            if (activeClass is not null && indent <= activeClassIndent)
            {
                activeClass = null;
                activeClassIndent = -1;
            }

            if (activeClass is not null && indent > activeClassIndent)
            {
                Match defMatch = PythonTestDefRegex.Match(line);
                if (defMatch.Success)
                {
                    string testName = defMatch.Groups["name"].Value;
                    string suite = string.IsNullOrEmpty(modulePath) ? activeClass : $"{modulePath}.{activeClass}";
                    string id = $"{suite}.{testName}";

                    output.Add(new DiscoveredTestItem
                    {
                        Id = id,
                        Suite = suite,
                        Name = testName,
                        Runner = TestRunnerKind.PythonUnittest,
                        FilePath = filePath,
                        LineNumber = i + 1,
                        LastStatus = TestRunStatus.NotRun,
                        ModulePath = modulePath,
                        FrameworkTag = "unittest"
                    });
                }
            }
        }
    }

    private async Task<bool> RunDotNetGroupAsync(
        string projectOrDir,
        List<DiscoveredTestItem> groupTests,
        StringBuilder rawOutput,
        CancellationToken cancellationToken)
    {
        string trxDir = Path.Combine(Path.GetTempPath(), "winuitoolbox-trx-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(trxDir);
        string trxPath = Path.Combine(trxDir, "results.trx");

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = File.Exists(projectOrDir)
                    ? (Path.GetDirectoryName(projectOrDir) ?? Environment.CurrentDirectory)
                    : projectOrDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true
            };

            psi.ArgumentList.Add("test");
            if (File.Exists(projectOrDir))
            {
                psi.ArgumentList.Add(projectOrDir);
                if (ProjectRequiresX64Platform(projectOrDir))
                {
                    psi.ArgumentList.Add("-p:Platform=x64");
                }
            }

            psi.ArgumentList.Add("--nologo");
            psi.ArgumentList.Add("--verbosity");
            psi.ArgumentList.Add("normal");
            psi.ArgumentList.Add("--logger");
            psi.ArgumentList.Add($"trx;LogFileName={trxPath}");

            // Build filter when targeting a manageable subset (avoid Windows command-line length overflow)
            if (groupTests.Count is > 0 and <= 40)
            {
                string filter = string.Join("|", groupTests.Select(t => $"FullyQualifiedName~{t.Suite}.{t.Name}"));
                psi.ArgumentList.Add("--filter");
                psi.ArgumentList.Add(filter);
            }

            (int exitCode, bool cancelled, string stdout, string stderr) = await RunTrackedProcessAsync(psi, cancellationToken);
            rawOutput.AppendLine($"=== dotnet test ({Path.GetFileName(projectOrDir)}) [exit {exitCode}] ===");
            if (!string.IsNullOrWhiteSpace(stdout)) rawOutput.AppendLine(stdout.TrimEnd());
            if (!string.IsNullOrWhiteSpace(stderr)) rawOutput.AppendLine(stderr.TrimEnd());

            if (cancelled)
            {
                return true;
            }

            if (File.Exists(trxPath))
            {
                ApplyTrxResults(trxPath, groupTests);
            }
            else
            {
                // Fallback status when build failed before producing TRX
                foreach (DiscoveredTestItem item in groupTests)
                {
                    item.LastStatus = exitCode == 0 ? TestRunStatus.Passed : TestRunStatus.Failed;
                    item.ErrorOutput = exitCode == 0 ? string.Empty : (string.IsNullOrWhiteSpace(stderr) ? stdout : stderr);
                }
            }

            return false;
        }
        finally
        {
            try
            {
                if (Directory.Exists(trxDir))
                {
                    Directory.Delete(trxDir, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }

    private async Task<bool> RunPythonTestsAsync(
        string rootDirectory,
        List<DiscoveredTestItem> pyTests,
        StringBuilder rawOutput,
        CancellationToken cancellationToken)
    {
        (string? pythonExe, _) = CodeRunnerService.ResolveRuntime(CodeLanguage.Python);
        if (string.IsNullOrEmpty(pythonExe))
        {
            rawOutput.AppendLine("Python runtime not found on PATH.");
            foreach (DiscoveredTestItem item in pyTests)
            {
                item.LastStatus = TestRunStatus.Failed;
                item.ErrorOutput = "Python runtime not found on PATH.";
            }
            return false;
        }

        var psi = new ProcessStartInfo
        {
            FileName = pythonExe,
            WorkingDirectory = rootDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true
        };

        if (Path.GetFileName(pythonExe).Equals("py.exe", StringComparison.OrdinalIgnoreCase))
        {
            psi.ArgumentList.Add("-3");
        }

        psi.ArgumentList.Add("-m");
        psi.ArgumentList.Add("unittest");
        psi.ArgumentList.Add("-v");

        foreach (DiscoveredTestItem item in pyTests)
        {
            psi.ArgumentList.Add(item.Id);
        }

        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";

        var sw = Stopwatch.StartNew();
        (int exitCode, bool cancelled, string stdout, string stderr) = await RunTrackedProcessAsync(psi, cancellationToken);
        sw.Stop();

        rawOutput.AppendLine($"=== python -m unittest [exit {exitCode}] ===");
        if (!string.IsNullOrWhiteSpace(stdout)) rawOutput.AppendLine(stdout.TrimEnd());
        if (!string.IsNullOrWhiteSpace(stderr)) rawOutput.AppendLine(stderr.TrimEnd());

        if (cancelled)
        {
            return true;
        }

        ParsePythonUnittestOutput(stderr, pyTests, sw.Elapsed.TotalMilliseconds / Math.Max(1, pyTests.Count));
        return false;
    }

    private async Task<(int ExitCode, bool Cancelled, string StdOut, string StdErr)> RunTrackedProcessAsync(
        ProcessStartInfo psi,
        CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = psi };
        lock (_gate)
        {
            if (_disposed)
            {
                return (-1, true, string.Empty, "Service disposed.");
            }
            _activeProcess = process;
        }

        try
        {
            if (!process.Start())
            {
                return (-1, false, string.Empty, $"Failed to start '{psi.FileName}'.");
            }

            Task<string> outTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> errTask = process.StandardError.ReadToEndAsync(cancellationToken);

            try
            {
                await process.WaitForExitAsync(cancellationToken);
                string stdout = await outTask;
                string stderr = await errTask;
                return (process.ExitCode, false, stdout, stderr);
            }
            catch (OperationCanceledException)
            {
                TryKillProcessTree(process);
                return (-1, true, string.Empty, "Test execution cancelled.");
            }
        }
        catch (Exception ex)
        {
            return (-1, false, string.Empty, ex.Message);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_activeProcess, process)) _activeProcess = null;
            }
        }
    }

    private static void ApplyTrxResults(string trxPath, List<DiscoveredTestItem> groupTests)
    {
        try
        {
            XDocument doc = XDocument.Load(trxPath);
            XNamespace ns = doc.Root?.GetDefaultNamespace() ?? XNamespace.None;

            // Map testId -> full storage/class/method name from TestDefinitions
            var defById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (XElement unitTest in doc.Descendants(ns + "UnitTest"))
            {
                string? testId = unitTest.Attribute("id")?.Value;
                XElement? tm = unitTest.Element(ns + "TestMethod");
                string? className = tm?.Attribute("className")?.Value;
                string? name = tm?.Attribute("name")?.Value;
                if (!string.IsNullOrEmpty(testId) && !string.IsNullOrEmpty(className) && !string.IsNullOrEmpty(name))
                {
                    string cleanClass = className.Split(',')[0].Trim();
                    defById[testId] = $"{cleanClass}.{name}";
                }
            }

            // Aggregate outcomes per test method (handling [Theory] multiple rows!)
            var resultsByTest = new Dictionary<DiscoveredTestItem, (TestRunStatus Status, double DurationMs, StringBuilder Errors)>();

            foreach (XElement result in doc.Descendants(ns + "UnitTestResult"))
            {
                string? testId = result.Attribute("testId")?.Value;
                string? testName = result.Attribute("testName")?.Value ?? string.Empty;
                string? outcome = result.Attribute("outcome")?.Value ?? string.Empty;
                string? durationStr = result.Attribute("duration")?.Value;

                string fullTarget = (testId is not null && defById.TryGetValue(testId, out string? defName))
                    ? defName
                    : testName;

                DiscoveredTestItem? matched = groupTests.FirstOrDefault(t =>
                    fullTarget.Equals(t.Id, StringComparison.OrdinalIgnoreCase) ||
                    fullTarget.StartsWith(t.Id + "(", StringComparison.OrdinalIgnoreCase) ||
                    testName.Equals(t.Id, StringComparison.OrdinalIgnoreCase) ||
                    testName.StartsWith(t.Id + "(", StringComparison.OrdinalIgnoreCase) ||
                    testName.Equals(t.Name, StringComparison.OrdinalIgnoreCase));

                if (matched is null)
                {
                    continue;
                }

                TestRunStatus rowStatus = outcome.ToLowerInvariant() switch
                {
                    "passed" => TestRunStatus.Passed,
                    "failed" => TestRunStatus.Failed,
                    "notexecuted" or "inconclusive" or "skipped" => TestRunStatus.Skipped,
                    _ => TestRunStatus.Failed
                };

                double ms = TimeSpan.TryParse(durationStr, out TimeSpan ts) ? ts.TotalMilliseconds : 0;

                XElement? errorInfo = result.Element(ns + "Output")?.Element(ns + "ErrorInfo");
                string errMsg = errorInfo?.Element(ns + "Message")?.Value ?? string.Empty;
                string stackTrace = errorInfo?.Element(ns + "StackTrace")?.Value ?? string.Empty;

                if (!resultsByTest.TryGetValue(matched, out var agg))
                {
                    agg = (rowStatus, ms, new StringBuilder());
                }
                else
                {
                    TestRunStatus combinedStatus = (agg.Status == TestRunStatus.Failed || rowStatus == TestRunStatus.Failed)
                        ? TestRunStatus.Failed
                        : (rowStatus == TestRunStatus.Passed ? TestRunStatus.Passed : agg.Status);
                    agg = (combinedStatus, agg.DurationMs + ms, agg.Errors);
                }

                if (!string.IsNullOrWhiteSpace(errMsg))
                {
                    agg.Errors.AppendLine(errMsg.Trim());
                }
                if (!string.IsNullOrWhiteSpace(stackTrace))
                {
                    agg.Errors.AppendLine(stackTrace.Trim());
                }

                resultsByTest[matched] = agg;
            }

            foreach (KeyValuePair<DiscoveredTestItem, (TestRunStatus Status, double DurationMs, StringBuilder Errors)> kvp in resultsByTest)
            {
                kvp.Key.LastStatus = kvp.Value.Status;
                kvp.Key.DurationMs = kvp.Value.DurationMs;
                kvp.Key.ErrorOutput = kvp.Value.Errors.ToString().Trim();
            }
        }
        catch
        {
            // Keep existing statuses if TRX parsing failed.
        }
    }

    private static void ParsePythonUnittestOutput(
        string stderr,
        List<DiscoveredTestItem> pyTests,
        double averageMs)
    {
        string[] lines = (stderr ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        // Parse per-test summary lines
        foreach (string line in lines)
        {
            Match m = PythonResultLineRegex.Match(line.Trim());
            if (!m.Success)
            {
                continue;
            }

            string method = m.Groups["method"].Value;
            string suite = m.Groups["suite"].Value;
            string outcome = m.Groups["outcome"].Value.ToLowerInvariant();

            DiscoveredTestItem? target = pyTests.FirstOrDefault(t =>
                t.Name.Equals(method, StringComparison.Ordinal) &&
                (t.Suite.Equals(suite, StringComparison.Ordinal) ||
                 t.Suite.EndsWith("." + suite, StringComparison.Ordinal) ||
                 suite.EndsWith("." + t.Suite, StringComparison.Ordinal)));

            if (target is null)
            {
                continue;
            }

            target.DurationMs = averageMs;
            target.LastStatus = outcome switch
            {
                "ok" or "expected failure" => TestRunStatus.Passed,
                "skipped" => TestRunStatus.Skipped,
                _ => TestRunStatus.Failed
            };
            if (target.LastStatus == TestRunStatus.Passed)
            {
                target.ErrorOutput = string.Empty;
            }
        }

        // Extract failure tracebacks between ==== sections
        string[] blocks = (stderr ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split("======================================================================", StringSplitOptions.RemoveEmptyEntries);

        foreach (string block in blocks)
        {
            string trimmed = block.Trim();
            if (!trimmed.StartsWith("FAIL:", StringComparison.Ordinal) &&
                !trimmed.StartsWith("ERROR:", StringComparison.Ordinal))
            {
                continue;
            }

            string firstLine = trimmed.Split('\n')[0];
            foreach (DiscoveredTestItem item in pyTests)
            {
                if (firstLine.Contains(item.Name, StringComparison.Ordinal))
                {
                    item.LastStatus = TestRunStatus.Failed;
                    item.ErrorOutput = trimmed;
                }
            }
        }
    }

    private static bool ProjectRequiresX64Platform(string csprojPath)
    {
        try
        {
            string xml = File.ReadAllText(csprojPath);
            return xml.Contains("<Platforms>x64</Platforms>", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string? FindEnclosingCsproj(
        string startDir,
        string rootDir,
        Dictionary<string, string?> cache)
    {
        if (cache.TryGetValue(startDir, out string? cached))
        {
            return cached;
        }

        string? current = startDir;
        string fullRoot = Path.GetFullPath(rootDir);

        while (!string.IsNullOrEmpty(current))
        {
            try
            {
                string? proj = Directory.EnumerateFiles(current, "*.csproj", SearchOption.TopDirectoryOnly).FirstOrDefault();
                if (proj is not null)
                {
                    cache[startDir] = proj;
                    return proj;
                }
            }
            catch
            {
                break;
            }

            if (current.Equals(fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = Path.GetDirectoryName(current);
        }

        cache[startDir] = null;
        return null;
    }

    private static string ComputePythonModulePath(string filePath, string rootDirectory)
    {
        string relative = Path.GetRelativePath(rootDirectory, filePath);
        if (relative.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
        {
            relative = relative[..^3];
        }

        string[] parts = relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(".", parts);
    }

    private static int CountIndent(string line)
    {
        int count = 0;
        foreach (char c in line)
        {
            if (c == ' ') count++;
            else if (c == '\t') count += 4;
            else break;
        }
        return count;
    }

    private static string StripCSharpComments(string line, ref bool inBlockComment)
    {
        var sb = new StringBuilder(line.Length);
        bool inString = false;
        bool inChar = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            char next = i + 1 < line.Length ? line[i + 1] : '\0';

            if (inBlockComment)
            {
                if (c == '*' && next == '/')
                {
                    inBlockComment = false;
                    i++;
                }
                continue;
            }

            if (inString)
            {
                sb.Append(c);
                if (c == '\\' && i + 1 < line.Length)
                {
                    sb.Append(line[++i]);
                }
                else if (c == '"')
                {
                    inString = false;
                }
                continue;
            }

            if (inChar)
            {
                sb.Append(c);
                if (c == '\\' && i + 1 < line.Length)
                {
                    sb.Append(line[++i]);
                }
                else if (c == '\'')
                {
                    inChar = false;
                }
                continue;
            }

            if (c == '/' && next == '/')
            {
                break;
            }

            if (c == '/' && next == '*')
            {
                inBlockComment = true;
                i++;
                continue;
            }

            if (c == '"') inString = true;
            else if (c == '\'') inChar = true;

            sb.Append(c);
        }

        return sb.ToString();
    }

    private static void TryKillProcessTree(Process? process)
    {
        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Ignore race if process already terminated.
        }
    }
}
