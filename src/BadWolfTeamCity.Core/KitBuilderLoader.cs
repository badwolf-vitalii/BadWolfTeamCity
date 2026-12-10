using System.Reflection;
using System.Runtime.Loader;
using BadWolfTeamCity.Kit.Abstractions;

namespace BadWolfTeamCity.Core;

public sealed record KitBuilderLoadResult(IKitBuilder? Builder, string? UnavailableReason);

/// <summary>Load a trusted optional provider; the public application has no private project reference.</summary>
public static class KitBuilderLoader
{
    public const string RelativePluginPath = "plugins/kit/BadWolfTeamCity.KitBuilder.dll";

    public static KitBuilderLoadResult Load(string assemblyPath)
    {
        try
        {
            var path = Path.GetFullPath(assemblyPath);
            if (!File.Exists(path))
                return new(null, "Install the optional kit builder DLL in plugins/kit and restart the application.");

            var context = new KitLoadContext(path);
            var assembly = context.LoadFromAssemblyPath(path);
            var candidates = assembly.GetExportedTypes()
                .Where(t => t.IsClass && !t.IsAbstract && !t.ContainsGenericParameters &&
                            typeof(IKitBuilder).IsAssignableFrom(t) &&
                            t.GetConstructor(Type.EmptyTypes) is not null).ToArray();
            if (candidates.Length != 1)
                return new(null, "The kit builder must expose exactly one public IKitBuilder implementation with a parameterless constructor.");

            var builder = (IKitBuilder)Activator.CreateInstance(candidates[0])!;
            return new(builder, null);
        }
        catch (Exception ex)
        {
            return new(null, "Could not load the kit builder: " + ex.GetBaseException().Message);
        }
    }

    private sealed class KitLoadContext(string assemblyPath) : AssemblyLoadContext(isCollectible: false)
    {
        private readonly AssemblyDependencyResolver _resolver = new(assemblyPath);
        private static readonly Assembly Contract = typeof(IKitBuilder).Assembly;

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var contractName = Contract.GetName();
            if (string.Equals(assemblyName.Name, contractName.Name, StringComparison.OrdinalIgnoreCase))
            {
                if (assemblyName.Version != contractName.Version)
                    throw new FileLoadException("Incompatible kit builder contract version. Rebuild the provider against the installed contract.");
                // Both sides use the same contract type identity, even when a
                // copy of the contract assembly is present in the plugin folder.
                return Contract;
            }

            var path = _resolver.ResolveAssemblyToPath(assemblyName);
            return path is null ? null : LoadFromAssemblyPath(path);
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
        }
    }
}
