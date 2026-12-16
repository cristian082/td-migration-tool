using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace TD.Migration.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute(string description) : Attribute
{
    public string Description { get; } = description;
    /// <summary>Se valorizzato, il test viene eseguito solo su questo sistema ("windows").</summary>
    public string? OnlyOn { get; init; }
}

public sealed class SkipException(string reason) : Exception(reason);

public static class Assert
{
    public static void True(bool cond, string message = "condizione falsa", [CallerArgumentExpression(nameof(cond))] string? expr = null)
    {
        if (!cond) throw new Exception($"{message} ({expr})");
    }

    public static void Equal<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{message ?? "Valori diversi"}: atteso «{expected}», ottenuto «{actual}»");
    }

    public static TEx Throws<TEx>(Action action) where TEx : Exception
    {
        try { action(); }
        catch (TEx e) { return e; }
        catch (Exception e) { throw new Exception($"Attesa {typeof(TEx).Name}, ottenuta {e.GetType().Name}: {e.Message}"); }
        throw new Exception($"Attesa {typeof(TEx).Name}, nessuna eccezione");
    }

    public static async Task<TEx> ThrowsAsync<TEx>(Func<Task> action) where TEx : Exception
    {
        try { await action(); }
        catch (TEx e) { return e; }
        catch (Exception e) { throw new Exception($"Attesa {typeof(TEx).Name}, ottenuta {e.GetType().Name}: {e.Message}"); }
        throw new Exception($"Attesa {typeof(TEx).Name}, nessuna eccezione");
    }
}

/// <summary>Cartella temporanea eliminata a fine test.</summary>
public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "td-test-" + Guid.NewGuid().ToString("N")[..8]);
    public TempDir() => Directory.CreateDirectory(Path);
    public string Sub(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);
    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories))
                try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
            Directory.Delete(Path, true);
        }
        catch { }
    }
}

public static class Runner
{
    public static async Task<int> Main(string[] args)
    {
        var filter = args.FirstOrDefault();
        var tests = typeof(Runner).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Select(m => (Method: m, Attr: m.GetCustomAttribute<TestAttribute>()))
            .Where(x => x.Attr is not null && (filter is null || x.Method.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(x => x.Method.DeclaringType!.Name).ThenBy(x => x.Method.MetadataToken)
            .ToList();
        int passed = 0, failed = 0, skipped = 0;
        var total = Stopwatch.StartNew();
        var results = new List<string>();
        foreach (var (m, attr) in tests)
        {
            var sw = Stopwatch.StartNew();
            string status;
            try
            {
                if (attr!.OnlyOn == "windows" && !OperatingSystem.IsWindows()) throw new SkipException("solo Windows");
                var r = m.Invoke(null, null);
                if (r is Task t) await t;
                status = "OK  "; passed++;
            }
            catch (Exception e)
            {
                var ex = e is TargetInvocationException tie ? tie.InnerException! : e;
                if (ex is SkipException s) { status = "SALT"; skipped++; Console.WriteLine($"[SALTATO] {m.Name}: {s.Message}"); }
                else { status = "FAIL"; failed++; Console.WriteLine($"[FALLITO] {m.Name}: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}"); }
            }
            var line = $"{status} {sw.ElapsedMilliseconds,6} ms  {m.Name} — {attr!.Description}";
            Console.WriteLine(line);
            results.Add(line);
        }
        Console.WriteLine($"\nRisultato: {passed} superati, {failed} falliti, {skipped} saltati ({total.Elapsed.TotalSeconds:0.0} s) su {RuntimeOS()}.");
        var outFile = Environment.GetEnvironmentVariable("TD_TEST_RESULTS");
        if (!string.IsNullOrEmpty(outFile))
            File.WriteAllLines(outFile, results.Append($"Risultato: {passed} superati, {failed} falliti, {skipped} saltati su {RuntimeOS()}"));
        return failed == 0 ? 0 : 1;
    }

    private static string RuntimeOS() => System.Runtime.InteropServices.RuntimeInformation.OSDescription;
}
