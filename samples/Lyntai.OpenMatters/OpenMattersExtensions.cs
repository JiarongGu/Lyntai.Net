using Lyntai.Memory;
using Lyntai.OpenMatters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lyntai;

public static class OpenMattersExtensions
{
    /// <summary>Register a <see cref="MatterBook"/> over a named memory engine. It changes nothing about the engine's own reads.</summary>
    /// <param name="builder">The Lyntai builder.</param>
    /// <param name="engine">The engine's name.</param>
    /// <param name="clock">Decides what day it is; null is the machine's.</param>
    public static LyntaiBuilder AddOpenMatters(this LyntaiBuilder builder, string engine, Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(sp => new MatterBook(sp.GetRequiredService<IMemoryEngineFactory>().Get(engine), clock));
        return builder;
    }
}
