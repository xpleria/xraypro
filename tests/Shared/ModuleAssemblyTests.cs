using System.Reflection;

namespace Xpleria.Xraypro.Tests.Shared;

/// <summary>Compiled into every test project; checks the module that the project tests.</summary>
public sealed class ModuleAssemblyTests
{
    private const string Prefix = "Xpleria.Xraypro.";

    [Fact]
    public void Compiled_module_refers_only_to_modules_it_may_use()
    {
        string testName = typeof(ModuleAssemblyTests).Assembly.GetName().Name!;
        Assert.EndsWith(".Tests", testName, StringComparison.Ordinal);
        string moduleName = testName[..^".Tests".Length];

        Assembly module = Assembly.Load(moduleName);

        IEnumerable<string> others = module.GetReferencedAssemblies()
            .Select(reference => reference.Name!)
            .Where(name => name.StartsWith(Prefix, StringComparison.Ordinal) && name != Prefix + "Core"
                && (moduleName, name) != (Prefix + "Sar.Gpu", Prefix + "Sar"));
        Assert.Empty(others);
    }
}
