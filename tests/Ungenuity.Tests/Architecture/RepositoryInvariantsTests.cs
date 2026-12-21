using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Ungenuity.Audio.Windows.Spatial;
using Ungenuity.Core.Interfaces;
using Ungenuity.Hardware.Hid.Registry;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.Tests.Architecture;

public sealed class RepositoryInvariantsTests
{
    private static readonly string[] ForbiddenWpfAssemblies =
    [
        "PresentationFramework",
        "PresentationCore",
        "WindowsBase",
        "System.Xaml",
    ];

    [Fact]
    public async Task EveryConcreteHeadsetDriver_AcceptsTraceLoggerAndIsRegisteredInDefaultRegistry()
    {
        Assembly hidAssembly = typeof(HeadsetDriverRegistry).Assembly;
        Type[] concreteDriverTypes = GetConcreteHeadsetDriverTypes(hidAssembly);

        Assert.NotEmpty(concreteDriverTypes);

        foreach (Type driverType in concreteDriverTypes)
        {
            bool hasTraceLoggerCtor = driverType
                .GetConstructors(BindingFlags.Public | BindingFlags.Instance)
                .Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(IHidTraceLogger)));

            Assert.True(
                hasTraceLoggerCtor,
                $"Concrete driver '{driverType.FullName}' must expose a public constructor accepting {nameof(IHidTraceLogger)}.");
        }

        var registry = HeadsetDriverRegistry.CreateDefault();
        var registeredDriverTypes = new HashSet<Type>();

        foreach (var descriptor in registry.RegisteredDescriptors)
        {
            IHeadsetDriver driver = descriptor.Factory();
            try
            {
                registeredDriverTypes.Add(driver.GetType());
            }
            finally
            {
                await driver.DisposeAsync();
            }
        }

        Type[] missingDrivers = concreteDriverTypes
            .Where(t => !registeredDriverTypes.Contains(t))
            .ToArray();

        Assert.True(
            missingDrivers.Length == 0,
            $"Concrete driver(s) missing from HeadsetDriverRegistry.CreateDefault(): {string.Join(", ", missingDrivers.Select(t => t.FullName))}");
    }

    [Fact]
    public void PresentationAssembly_DoesNotReferenceUiHidOrAudioAssemblies()
    {
        string[] referencedNames = typeof(MainViewModel).Assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToArray();

        Assert.DoesNotContain(referencedNames, n => n.Contains("Avalonia", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, n => n.Contains("HidSharp", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, n => n.Contains("NAudio", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, n => n.Contains("Ungenuity.Hardware.Hid", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, n => n.Contains("Ungenuity.Audio.Windows", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, n =>
            ForbiddenWpfAssemblies.Contains(n, StringComparer.OrdinalIgnoreCase) ||
            n.StartsWith("System.Windows", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void PresentationViewModels_DoNotReferenceConcreteHardwareDrivers()
    {
        Assembly hidAssembly = typeof(HeadsetDriverRegistry).Assembly;
        Type[] concreteDriverTypes = GetConcreteHeadsetDriverTypes(hidAssembly);
        var concreteDriverSet = new HashSet<Type>(concreteDriverTypes);
        Assert.NotEmpty(concreteDriverSet);

        Assembly presentationAssembly = typeof(MainViewModel).Assembly;
        Type[] viewModelTypes = presentationAssembly
            .GetTypes()
            .Where(t =>
                string.Equals(t.Namespace, "Ungenuity.Presentation.ViewModels", StringComparison.Ordinal) ||
                t.Name.EndsWith("ViewModel", StringComparison.Ordinal))
            .ToArray();

        Assert.NotEmpty(viewModelTypes);

        const BindingFlags MemberFlags =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        foreach (Type vmType in viewModelTypes)
        {
            foreach (FieldInfo field in vmType.GetFields(MemberFlags))
            {
                AssertNoHardwareDriverType(vmType, $"field '{field.Name}'", field.FieldType, hidAssembly, concreteDriverSet);
            }

            foreach (PropertyInfo property in vmType.GetProperties(MemberFlags))
            {
                AssertNoHardwareDriverType(vmType, $"property '{property.Name}'", property.PropertyType, hidAssembly, concreteDriverSet);
            }

            foreach (ConstructorInfo ctor in vmType.GetConstructors(MemberFlags))
            {
                foreach (ParameterInfo parameter in ctor.GetParameters())
                {
                    AssertNoHardwareDriverType(vmType, $"constructor parameter '{parameter.Name}'", parameter.ParameterType, hidAssembly, concreteDriverSet);
                }
            }

            foreach (MethodInfo method in vmType.GetMethods(MemberFlags))
            {
                AssertNoHardwareDriverType(vmType, $"method '{method.Name}' return type", method.ReturnType, hidAssembly, concreteDriverSet);

                foreach (ParameterInfo parameter in method.GetParameters())
                {
                    AssertNoHardwareDriverType(vmType, $"method '{method.Name}' parameter '{parameter.Name}'", parameter.ParameterType, hidAssembly, concreteDriverSet);
                }
            }
        }

        string repoRoot = FindRepositoryRoot();
        string viewModelsDir = Path.Combine(repoRoot, "src", "Ungenuity.Presentation", "ViewModels");
        string[] vmFiles = Directory.GetFiles(viewModelsDir, "*.cs", SearchOption.AllDirectories);
        Assert.NotEmpty(vmFiles);

        string[] driverTypeNames = concreteDriverTypes.Select(t => t.Name).ToArray();
        foreach (string vmFile in vmFiles)
        {
            string source = File.ReadAllText(vmFile);
            foreach (string driverName in driverTypeNames)
            {
                Assert.False(
                    source.Contains(driverName, StringComparison.Ordinal),
                    $"ViewModel source file '{Path.GetFileName(vmFile)}' must not reference concrete driver '{driverName}'.");
            }
        }
    }

    [Fact]
    public void SpatialAudioService_UsesLocaleIndependentWindowsSonicGuid()
    {
        const string expectedGuid = "{b53d940c-b846-4831-9f76-d102b9b725a0}";

        Assert.Equal(expectedGuid, SpatialAudioService.WindowsSonicFormat);

        string repoRoot = FindRepositoryRoot();
        string sourcePath = Path.Combine(
            repoRoot,
            "src",
            "Ungenuity.Audio.Windows",
            "Spatial",
            "SpatialAudioService.cs");

        string content = File.ReadAllText(sourcePath);

        Assert.Contains($"WindowsSonicFormat = \"{expectedGuid}\"", content, StringComparison.Ordinal);
        Assert.DoesNotContain("Windows Sonic for Headphones", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void InstallerScript_UsesLocaleIndependentUsersSidAndSafeIcaclsQuoting()
    {
        string repoRoot = FindRepositoryRoot();
        string issPath = Path.Combine(repoRoot, "installer", "Ungenuity.iss");
        string issContent = File.ReadAllText(issPath);
        string[] lines = File.ReadAllLines(issPath);

        string[] grantLines = lines
            .Where(line => line.Contains("/grant", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        Assert.True(
            grantLines.Length >= 2,
            $"Expected at least 2 icacls /grant lines in installer/Ungenuity.iss ([Run] and ssPostInstall), found {grantLines.Length}.");

        foreach (string line in grantLines)
        {
            Assert.True(
                line.Contains("*S-1-5-32-545", StringComparison.Ordinal),
                $"icacls /grant line must use well-known SID *S-1-5-32-545: {line.Trim()}");
        }

        Assert.False(
            Regex.IsMatch(issContent, @"(?i)\bUsers:"),
            "installer/Ungenuity.iss must not reference English 'Users:' in ACL commands.");

        string[] icaclsLines = lines
            .Where(line =>
                line.Contains("icacls", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("/grant", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        foreach (string line in icaclsLines)
        {
            Assert.False(
                Regex.IsMatch(line, @"\\"""),
                $"icacls line must not have a trailing backslash before a closing quote: {line.Trim()}");
        }

        Assert.False(
            Regex.IsMatch(issContent, @"(?i)config\\"),
            "installer/Ungenuity.iss must not append a trailing backslash after 'config'.");
    }

    [Fact]
    public void ReleaseVersionStrings_MatchAcrossBuildPropsAvaloniaInstallerAndReleaseScript()
    {
        string repoRoot = FindRepositoryRoot();

        string buildPropsPath = Path.Combine(repoRoot, "Directory.Build.props");
        string buildPropsVersion = XDocument.Load(buildPropsPath)
            .Descendants("Version")
            .Single()
            .Value
            .Trim();

        string avaloniaCsprojPath = Path.Combine(
            repoRoot,
            "src",
            "Ungenuity.App.Avalonia",
            "Ungenuity.App.Avalonia.csproj");
        XDocument avaloniaCsproj = XDocument.Load(avaloniaCsprojPath);
        Assert.Empty(avaloniaCsproj.Descendants("Version"));
        Assert.Empty(avaloniaCsproj.Descendants("AssemblyVersion"));
        Assert.Empty(avaloniaCsproj.Descendants("FileVersion"));

        string issPath = Path.Combine(repoRoot, "installer", "Ungenuity.iss");
        string issText = File.ReadAllText(issPath);
        Match issMatch = Regex.Match(issText, @"#define\s+MyAppVersion\s+""([^""]+)""");
        Assert.True(issMatch.Success, "Could not parse #define MyAppVersion from installer/Ungenuity.iss.");
        string issVersion = issMatch.Groups[1].Value.Trim();

        string releaseScriptPath = Path.Combine(repoRoot, "scripts", "build-release.ps1");
        string releaseScriptText = File.ReadAllText(releaseScriptPath);
        Match scriptMatch = Regex.Match(releaseScriptText, @"\[string\]\$Version\s*=\s*""([^""]+)""");
        Assert.True(scriptMatch.Success, "Could not parse [string]$Version default from scripts/build-release.ps1.");
        string scriptVersion = scriptMatch.Groups[1].Value.Trim();

        var versions = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Directory.Build.props"] = buildPropsVersion,
            ["installer/Ungenuity.iss"] = issVersion,
            ["scripts/build-release.ps1"] = scriptVersion,
        };

        foreach (var (source, version) in versions)
        {
            Assert.True(
                Regex.IsMatch(version, @"^\d+\.\d+\.\d+$"),
                $"Version '{version}' in '{source}' must match major.minor.patch.");
        }

        string distinctSummary = string.Join(", ", versions.Select(kvp => $"{kvp.Key}={kvp.Value}"));
        Assert.True(
            versions.Values.Distinct(StringComparer.Ordinal).Count() == 1,
            $"Version mismatch across release files: {distinctSummary}");
    }

    private static Type[] GetConcreteHeadsetDriverTypes(Assembly hidAssembly) =>
        hidAssembly
            .GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && typeof(IHeadsetDriver).IsAssignableFrom(t))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToArray();

    private static void AssertNoHardwareDriverType(
        Type ownerType,
        string memberDescription,
        Type candidateType,
        Assembly hidAssembly,
        HashSet<Type> concreteDriverSet)
    {
        foreach (Type visited in EnumerateReferencedTypes(candidateType))
        {
            Assert.False(
                concreteDriverSet.Contains(visited) || visited.Assembly == hidAssembly,
                $"ViewModel '{ownerType.FullName}' {memberDescription} must not reference hardware type '{visited.FullName}'.");
        }
    }

    private static IEnumerable<Type> EnumerateReferencedTypes(Type root)
    {
        var visited = new HashSet<Type>();
        var stack = new Stack<Type>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            Type current = stack.Pop();
            if (!visited.Add(current))
            {
                continue;
            }

            yield return current;

            if (current.HasElementType && current.GetElementType() is { } elementType)
            {
                stack.Push(elementType);
            }

            if (current.IsGenericType)
            {
                foreach (Type arg in current.GetGenericArguments())
                {
                    stack.Push(arg);
                }
            }
        }
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Ungenuity.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new InvalidOperationException(
            $"Could not locate repository root containing 'Ungenuity.sln' starting from '{AppContext.BaseDirectory}'.");
    }
}
