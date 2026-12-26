using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;
using Shadow.Core;
using Testcontainers.MsSql;

namespace Shadow.Runner;

// Runs only the two compiled local programs. This is a developer harness for disposable data.
public sealed class Lab : IAsyncDisposable
{
    private readonly MsSqlContainer? container;
    private readonly string master;
    public string Root { get; }

    private Lab(MsSqlContainer? container, string server)
    {
        this.container = container;
        master = new SqlConnectionStringBuilder(server) { InitialCatalog = "master", Pooling = false }.ConnectionString;
        Root = FindRoot();
    }

    // The source tree this build came from: the nearest folder above the binaries with Shadow.slnx.
    public static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Shadow.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("Run from a built Shadow source tree.");
    }

    public static async Task<Lab> OpenAsync()
    {
        var supplied = Environment.GetEnvironmentVariable("SHADOW_SQL");
        if (!string.IsNullOrWhiteSpace(supplied)) return new Lab(null, supplied);
        var instance = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
        try
        {
            await instance.StartAsync();
            return new Lab(instance, instance.GetConnectionString());
        }
        catch
        {
            await instance.DisposeAsync();
            throw;
        }
    }

    // `candidate` runs the modern app from another build folder, such as a mutant built for the
    // evaluation, instead of this source tree's own build. The legacy app always comes from here.
    public async Task<Sandbox> CreateAsync(bool modern, string variant = "clean", DelegatingHandler? intercept = null,
        string? candidate = null)
    {
        if (candidate != null && !modern) throw new ArgumentException("Only the modern app can come from a candidate build.");
        if (candidate != null) CheckCandidate(candidate);
        string name = "ShadowWeek1_" + (modern ? "Modern_" : "Legacy_") + Guid.NewGuid().ToString("N");
        await ExecuteAsync(master, $"CREATE DATABASE [{name}]");
        var store = new SqlConnectionStringBuilder(master) { InitialCatalog = name }.ConnectionString;
        var sandbox = new Sandbox(store, () => ExecuteAsync(master, $"DROP DATABASE [{name}]"), intercept);
        try
        {
            await ExecuteAsync(master, $"ALTER DATABASE [{name}] SET ALLOW_SNAPSHOT_ISOLATION ON");
            await ExecuteAsync(master, $"ALTER DATABASE [{name}] SET CHANGE_TRACKING = ON (CHANGE_RETENTION = 1 DAYS, AUTO_CLEANUP = ON)");
            var app = modern ? "Northstar.Modern" : "Northstar.Legacy";
            var folder = candidate ?? Path.Combine(Root, "src", app, "bin", Configuration, "net10.0");
            await sandbox.StartAsync(folder, app, modern ? variant : "clean");
            return sandbox;
        }
        catch
        {
            await sandbox.DisposeAsync();
            throw;
        }
    }

#if DEBUG
    private const string Configuration = "Debug";
#else
    private const string Configuration = "Release";
#endif

    // Runs the cutover migration once, as its own process like the apps, from this tree's build of
    // Northstar.Migrator or from `folder`, another build of it. Its exit code and output stand in for
    // modern's reply at step 0; if it does not finish in time, that reply counts as lost.
    public async Task<Reply> MigrateAsync(string legacy, string modern, string variant, string? folder = null)
    {
        folder ??= Path.Combine(Root, "src", "Northstar.Migrator", "bin", Configuration, "net10.0");
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = folder, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add("Northstar.Migrator.dll");
        start.Environment.Remove("SHADOW_SQL");
        start.Environment["ConnectionStrings__Legacy"] = legacy;
        start.Environment["ConnectionStrings__Modern"] = modern;
        start.Environment["NORTHSTAR_VARIANT"] = variant;
        using var process = Process.Start(start) ?? throw new Exception("Failed to start Northstar.Migrator");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            return Reply.Lost("The migrator did not finish within 60 seconds.");
        }
        return Reply.Received(process.ExitCode, (await output + await errors).Trim());
    }

    /// <summary>A migrator build folder must exist and hold a built Northstar.Migrator.dll.</summary>
    public static void CheckMigrator(string folder)
    {
        if (!File.Exists(Path.Combine(folder, "Northstar.Migrator.dll")))
            throw new FileNotFoundException($"No Northstar.Migrator.dll in the migrator build folder '{folder}'.");
    }

    /// <summary>A candidate build folder must exist and hold a built Northstar.Modern.dll.</summary>
    public static void CheckCandidate(string folder)
    {
        if (!File.Exists(Path.Combine(folder, "Northstar.Modern.dll")))
            throw new FileNotFoundException($"No Northstar.Modern.dll in the candidate build folder '{folder}'.");
    }

    internal static async Task ExecuteAsync(string connection, string sql)
    {
        await using var db = new SqlConnection(connection);
        await db.OpenAsync();
        await using var command = new SqlCommand(sql, db) { CommandTimeout = 60 };
        await command.ExecuteNonQueryAsync();
    }

    public ValueTask DisposeAsync() => container?.DisposeAsync() ?? ValueTask.CompletedTask;
}

// `intercept`, when given, sits between Shadow and the real app. Tests use it to inject faults
// on Shadow's side of the HTTP boundary, so the Northstar apps never change.
public sealed class Sandbox(string connection, Func<Task> drop, DelegatingHandler? intercept = null) : IAsyncDisposable
{
    // A request is sent in camelCase, and a field that is null is left out, so the app sees it missing.
    public static readonly JsonSerializerOptions RequestJson =
        new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private Process? process;
    public HttpClient Http { get; } = new(Network(intercept)) { Timeout = TimeSpan.FromSeconds(20) };
    public string Connection => connection;

    internal async Task StartAsync(string folder, string app, string variant)
    {
        var command = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = folder, UseShellExecute = false, RedirectStandardOutput = true
        };
        command.ArgumentList.Add(app + ".dll");
        command.ArgumentList.Add("--urls");
        command.ArgumentList.Add("http://127.0.0.1:0");
        command.Environment.Remove("SHADOW_SQL");
        command.Environment["ConnectionStrings__Store"] = connection;
        command.Environment["NORTHSTAR_VARIANT"] = variant;
        command.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        process = Process.Start(command) ?? throw new Exception("Failed to start " + app);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        while (await process.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
        {
            if (!line.StartsWith("READY ", StringComparison.Ordinal)) continue;
            Http.BaseAddress = new Uri(line[6..]);
            _ = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            return;
        }
        throw new InvalidOperationException(app + " failed during startup.");
    }

    // Never throws because of what the target sends back. A response that never arrives,
    // because the connection failed or the request timed out, is recorded as status 0.
    public async Task<Reply> CheckoutAsync(Checkout request)
    {
        try
        {
            // The fault is Shadow's instruction to itself, never part of the request.
            using var response = await Http.PostAsJsonAsync("/checkout", request with { Fault = null }, RequestJson);
            return Reply.Received((int)response.StatusCode, await response.Content.ReadAsStringAsync());
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // HttpClient reports its own timeout as TaskCanceledException. No caller token is used here.
            return Reply.Lost(ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static HttpMessageHandler Network(DelegatingHandler? intercept)
    {
        var network = new HttpClientHandler { UseProxy = false };
        if (intercept is null) return network;
        intercept.InnerHandler = network;
        return intercept;
    }

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        if (process != null)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            process.Dispose();
        }
        // The name in drop() was generated here and CREATE DATABASE succeeded.
        await drop();
    }
}
