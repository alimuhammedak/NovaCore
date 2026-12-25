using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace NovaCore.AspNetCore.Hosting;

/// <summary>
/// Bound from the <c>HealthChecks</c> section: the management port <see cref="HostingExtensions.UseCoreProbes"/> answers on.
/// </summary>
internal sealed class ProbeOptions
{
    public const string SectionName = "HealthChecks";

    [Range(1, 65535)]
    public int? ProbePort { get; set; }
}

[OptionsValidator]
internal sealed partial class ProbeOptionsValidator : IValidateOptions<ProbeOptions>;
