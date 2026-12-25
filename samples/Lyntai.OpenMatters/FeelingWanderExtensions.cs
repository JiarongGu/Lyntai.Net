using Lyntai.Memory;
using Lyntai.Memory.Linking;
using Lyntai.OpenMatters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lyntai;

public static class FeelingWanderExtensions
{
    /// <summary>Register a <see cref="FeelingWander"/> over a named engine built with <c>UseGraph(lenses: FeelingWander.Lenses)</c>, and
    /// link its moments by thread. The engine's other reads stay as they were.</summary>
    /// <param name="builder">The Lyntai builder.</param>
    /// <param name="engine">The engine's name.</param>
    /// <param name="threadKey">The metadata key that names a thread. The container has one: a host that already calls
    /// <c>AddMemoryThreadLinking</c> passes the key it uses there.</param>
    public static LyntaiBuilder AddFeelingWander(this LyntaiBuilder builder, string engine, string threadKey = FeelingWander.DefaultThreadKey)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddMemoryThreadLinking(new ThreadLinkingOptions { Key = threadKey });
        builder.Services.TryAddSingleton(sp => new FeelingWander(sp.GetRequiredService<IMemoryEngineFactory>().Get(engine), threadKey));
        return builder;
    }
}
