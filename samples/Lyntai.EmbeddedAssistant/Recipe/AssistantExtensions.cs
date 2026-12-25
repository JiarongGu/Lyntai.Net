using Lyntai.EmbeddedAssistant;
using Lyntai.Memory;
using Microsoft.Extensions.DependencyInjection;

namespace Lyntai;

public static class AssistantExtensions
{
    /// <summary>Register an <see cref="Assistant"/> and its <see cref="Desk"/>. The model, the storage, the application's own tools and who
    /// is asked before a change are the host's to add on the same builder.</summary>
    /// <param name="builder">The Lyntai builder.</param>
    /// <param name="options">What the host decides about it.</param>
    public static LyntaiBuilder AddEmbeddedAssistant(this LyntaiBuilder builder, AssistantOptions options)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(options);
        builder.AddMemoryEngine("desk", engine => engine.UseGraph());
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(sp => new Desk(sp.GetRequiredService<IMemoryEngineFactory>().Get("desk"), sp.GetService<TimeProvider>()));
        builder.Services.AddSingleton<Assistant>();
        return builder
            .AddTool(sp => DeskTools.FindTool(sp.GetRequiredService<Desk>()))
            .AddTool(sp => DeskTools.TakenBackTool(sp.GetRequiredService<Desk>()));
    }
}
