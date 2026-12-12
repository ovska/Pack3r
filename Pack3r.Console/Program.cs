using System.Diagnostics;
using System.Text;
using DotMake.CommandLine;
using Pack3r.Extensions;
using Pack3r.IO;
using Pack3r.Logging;
using Pack3r.Models;
using Pack3r.Parsers;
using Pack3r.Progress;
using Pack3r.Services;
using Pure.DI;

namespace Pack3r.Console;

public class Program
{
    internal static IConfiguration SetupDI()
    {
        return DI.Setup("Composition")
            .DefaultLifetime(Lifetime.Scoped)
            .Bind<IResourceParser>(1).To<MapscriptParser>()
            .Bind<IResourceParser>(2).To<SoundscriptParser>()
            .Bind<IResourceParser>(3).To<SpeakerScriptParser>()
            .Bind<IShaderParser>().To<ShaderParser>()
            .Bind<IMapFileParser>().To<MapFileParser>()
            .Bind<IReferenceParser>(1).To<AseParser>()
            .Bind<IReferenceParser>(2).To<Md3Parser>()
            .Bind<IReferenceParser>(3).To<SkinParser>()
            .Bind<IReferenceParser>(4).To<ObjParser>()
            .Bind<IResourceRefParser>().To<ResourceRefParser>()
            .Bind<IAssetService>().To<AssetService>()
            .Bind<LoggerBase>().To<LoggerBase>()
            .Bind<ILogger<TT>>().To<Logger<TT>>()
            .Bind<ILineReader>().To<FSLineReader>()
            .Bind<IProgressManager>().To<ConsoleProgressManager>()
            .Bind<IIntegrityChecker>().To<IntegrityChecker>()
            .Bind<AppLifetime>().To<AppLifetime>()
            .Bind().To(ctx => { ctx.Inject<PackOptionsWrapper>(out var wrapper); return wrapper.Value; })
            .Root<App>("Application")
            .Arg<PackOptions>("options", "options");
    }

    public static Task<int> Main(string[] args)
    {
        if (args.Length == 0)
        {
            if (AskArgs() is not { } valid)
            {
                return Task.FromResult(-1);
            }

            args = valid;
        }

        var settings = new CliSettings
        {
            Theme = new CliTheme(CliTheme.Default)
            {
                DefaultBgColor = System.Console.BackgroundColor,
            },
        };

        // the map tools have a root of their own, so their help doesn't show the packer's map argument
        if (MapToolsCommand.IsCommand(args[0]))
        {
            return Cli.RunAsync<MapToolsCommand>(args, settings);
        }

        return Cli.RunAsync<RootCommand>(args, settings);
    }

    public static async Task<int> Execute(PackOptions options)
    {
        using var composition = new Composition(options);

        App app = composition.Application;
        CancellationToken cancellationToken = app.Lifetime.CancellationToken;
        bool fileCreated = false;

        if (!options.DryRun &&
            !options.Overwrite &&
            options.Pk3File is { Exists: true } pk3File)
        {
            if (options.LogLevel == LogLevel.None)
                return -1;

            if (!PromptOverwrite(pk3File))
                return 0;
        }

        try
        {
            PrintDetails(options, app.Logger);

            var startTime = Stopwatch.GetTimestamp();

            PackResult result;

            Stream destination;

            if (!options.DryRun)
            {
                destination = new FileStream(options.Pk3File.FullName, FileMode.Create, FileAccess.Write, FileShare.None);
                fileCreated = true;
            }
            else
            {
                destination = new CountingStream();
            }

            using (destination)
            {
                // starts compressing the bsp and lightmaps while the map is being parsed
                PackSession session = app.Packager.Begin(destination, cancellationToken);

                try
                {
                    // map keeps read-locks for pk3s it encounters, so keep it alive for as little time as possible.
                    // CreateZip disposes the session, which waits for the compression to stop, before the map
                    using Map map = app.AssetService.GetPackingData(cancellationToken);
                    result = await app.Packager.CreateZip(map, session, cancellationToken);
                }
                finally
                {
                    await session.DisposeAsync();
                }
            }

            TimeSpan elapsed = Stopwatch.GetElapsedTime(startTime);

            app.Logger.Drain();

            string output = !options.DryRun ? $" to '{options.Pk3File.FullName}'" : "";
            app.Logger.System($"Finished in {elapsed.TotalSeconds:F1} seconds, {result}, pk3 size: {result.Size()}{output}");

            return 0;
        }
        catch (Exception e)
        {
            if (fileCreated)
            {
                try
                {
                    File.Delete(options.Pk3File!.FullName);
                }
                catch (Exception e2)
                {
                    e = new AggregateException("Failed to delete partial pk3", e, e2);
                }
            }

            app.Lifetime.HandleException(e);
            return -1;
        }
    }

    private static void PrintDetails(PackOptions options, ILogger<Program> appLogger)
    {
        StringBuilder sb = new();

        sb.AppendLine($"Packer v{Global.Version} https://github.com/ovska/Pack3r/");

        sb.Append(options.DryRun ? "\tRunning a dry run for map " : "\tPacking map ");
        sb.Append(Path.GetFileNameWithoutExtension(options.MapFile.Name.AsSpan()));

        if (options.OnlySource)
        {
            sb.Append(" source");
        }

        if (!options.DryRun)
        {
            if (options.Rename is { Length: > 0 })
            {
                sb.Append(" as ");
                sb.Append(options.Rename);
            }

            sb.Append(" to ");
            sb.Append(options.Pk3File?.FullName ?? "<n/a>");

            if (options is { Overwrite: true, Pk3File.Exists: true })
            {
                sb.Append(" (overwriting existing file)");
            }
        }
        else
        {
            sb.Append(" without creating a pk3");
        }

        sb.AppendLine(".");

        sb.Append(
            options.RequireAllAssets
                ? "\tAll assets are required."
                : "\tMissing assets are ignored.");

        sb.AppendLine();
        sb.Append(options.LoadPk3s ? "\tPk3s in etmain are scanned." : "\tPk3s in etmain are not scanned.");

        if (options.SmallestSize)
        {
            sb.Append("\tCompressing at the highest level.");
        }

        sb.Append("\tLogging verbosity is '");
        sb.Append(options.LogLevel);
        sb.Append("'.");
        sb.AppendLine();

        if (options.ModFolders is { Count: > 0 })
        {
            sb.Append("\tMod folders are scanned: ");
            sb.AppendJoin(", ", options.ModFolders);
            sb.AppendLine();
        }

        appLogger.System($"{sb.ToString()}");
    }

    private static bool PromptOverwrite(FileInfo pk3)
    {
        System.Console.ForegroundColor = ConsoleColor.Red;
        System.Console.Write($"Output file already exists: ");
        System.Console.ResetColor();
        System.Console.WriteLine(pk3.FullName);
        System.Console.Write("Overwrite? ");
        System.Console.ForegroundColor = ConsoleColor.Cyan;
        System.Console.WriteLine("Y/N");
        System.Console.ResetColor();
        return System.Console.ReadLine().AsSpan().Trim().EqualsF("y");
    }

    private static string[]? AskArgs()
    {
        if (OperatingSystem.IsWindows())
        {
            if (OpenFileDialog.OpenFile(out string file) && !string.IsNullOrEmpty(file))
            {
                return [file];
            }

            return null;
        }

        System.Console.WriteLine($"Pack3r {Global.Version}");
        System.Console.WriteLine("For more options, run Pack3r through the command line");
        System.Console.WriteLine("Enter path to .map file:");
        string? res = System.Console.ReadLine()?.Trim();

        if (res is not null)
        {
            return [res];
        }

        return [];
    }
}

internal sealed record App(
    ILogger<Program> Logger,
    IAssetService AssetService,
    Packager Packager,
    AppLifetime Lifetime,
    [Tag("options")] PackOptionsWrapper Options) // <- required for DI to generate it
{
}

// pureDI hack
internal sealed class PackOptionsWrapper([Tag("options")] PackOptions value)
{
    public PackOptions Value => value;
}
