using System.Runtime.CompilerServices;

namespace Nulifyer.Kerberos.Tests.Lab;

/// <summary>A test with several inputs that needs the lab. It is skipped elsewhere.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class LabTheoryAttribute : TheoryAttribute
{
    public LabTheoryAttribute([CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
        : base(file, line)
    {
        Skip = LabEnvironment.IsPresent ? null : "Needs the lab: see .agents/TESTING.md.";
    }
}
