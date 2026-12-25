using Lyntai.Companions;
using Lyntai.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lyntai;

/// <summary>Registers what companions share.</summary>
public static class CompanionsExtensions
{
    /// <summary>Register <see cref="SharedWords"/> over a named memory engine; <see cref="SharedWords.CompanionOf"/> gives each companion
    /// its own memory beside them. It changes nothing about the engine's own reads.</summary>
    /// <param name="builder">The Lyntai builder.</param>
    /// <param name="engine">The engine's name.</param>
    /// <param name="task">The task the shared words are kept under.</param>
    public static LyntaiBuilder AddSharedWords(this LyntaiBuilder builder, string engine, string task = "said")
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(sp => new SharedWords(sp.GetRequiredService<IMemoryEngineFactory>().Get(engine), task));
        return builder;
    }
}
