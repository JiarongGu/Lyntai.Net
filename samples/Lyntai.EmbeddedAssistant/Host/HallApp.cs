using Microsoft.Extensions.DependencyInjection;

namespace Lyntai.EmbeddedAssistant;

/// <summary>The application with its assistant put in. An application that already has a container makes the same
/// <c>AddLyntai</c> call on its own services; one that has none keeps this one to itself, as here.</summary>
public static class HallApp
{
    /// <param name="folder">The application's own data folder; the assistant keeps to a folder inside it.</param>
    /// <param name="calendar">The application's own object.</param>
    /// <param name="ask">Asks the person before anything changes.</param>
    /// <param name="model">Registers the model: the one line that differs between a stand-in, a local model and a hosted one. An agent that may take
    /// over is registered here too.</param>
    public static ServiceProvider Open(string folder, HallCalendar calendar, Func<string, CancellationToken, Task<bool>> ask, Action<LyntaiBuilder> model)
    {
        var services = new ServiceCollection();
        services.AddLyntai(cfg =>
        {
            model(cfg);
            cfg.AddLiveModelRouting()                                                       // lets a settings screen change the model while it runs
                .UseFileSystemStorage(o => o.Root = Path.Combine(folder, "assistant"))
                .AddMcpToolHost()                                                               // offers the desk and the calendar to such an agent
                .AddHallAssistant(calendar, ask, folder);
        });
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
    }

    /// <summary>What a person is shown under an answer: the original words behind each number, and whether they still hold.</summary>
    public static IEnumerable<string> Lines(IEnumerable<Source> sources) => sources.Select(s => s.State switch
    {
        SourceState.NeverShown => $"  [{s.Id}] is not on the desk: do not rely on it",
        SourceState.Gone => $"  [{s.Id}] NO LONGER HOLDS{(s.Item?.Entry.Validity is { EndedReason: { } why } v ? $" ({why}{(v.SupersededBy is { } by ? $", now [{by.Id}]" : "")})" : "")}: {From(s.Item)}",
        _ => $"  [{s.Id}] {From(s.Item)}",
    });

    private static string From(DeskItem? item) => item is null ? "" : $"{item.Title ?? item.By + " said"}: \"{item.Text}\"";
}
