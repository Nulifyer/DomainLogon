using System.Runtime.CompilerServices;

namespace Nulifyer.Kerberos.Tests.Lab;

/// <summary>A test that needs the lab. It is skipped elsewhere.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class LabFactAttribute : FactAttribute
{
    public LabFactAttribute([CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
        : base(file, line)
    {
        Skip = LabEnvironment.IsPresent ? null : "Needs the lab: see .agents/TESTING.md.";
    }
}
