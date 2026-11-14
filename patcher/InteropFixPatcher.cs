using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using BepInEx;
using BepInEx.Preloader.Core.Patching;
using Mono.Cecil;
using CecilModule = Mono.Cecil.ModuleDefinition;
using TypeAttributes = System.Reflection.TypeAttributes;

namespace DereliktVR.InteropFix
{
    // Il2CppInterop (BepInEx 6 be.793) writes the NestedClass metadata table of some
    // generated assemblies out of order for Unity 6000.4 games. The CLR binary-searches that
    // table, so nested types it cannot find become extra top-level types, and the seven
    // compiler-generated "<>O" delegate caches in UnityEngine.CoreModule collide:
    // BadImageFormatException "Duplicate type with name '<>O'", and the chainloader dies in
    // SetupUnityLogging with "Could not load ... UnityEngine.CoreModule".
    //
    // System.Reflection.Metadata resolves declaring types with the same binary search as the
    // CLR, so it finds exactly the broken files, and a Mono.Cecil round trip (which reads the
    // table linearly and writes it sorted) repairs them.
    //
    // The generated files cannot be replaced in place: by the time patchers run, BepInEx's
    // startup holds the broken ones open without delete sharing. So repaired copies live in
    // BepInEx/cache/DereliktVR-interop, rebuilt only when the original changes, and a
    // resolver on the default load context hands them out by name. Default-context Resolving
    // runs before AppDomain.AssemblyResolve, where BepInEx probes the interop folder.
    [PatcherPluginInfo("visuwyg.derelikt.vr.interopfix", "DERELIKT VR Interop Fix", "0.3.0")]
    public class InteropFixPatcher : BasePatcher
    {
        static readonly Dictionary<string, string> Repaired = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static bool _hooked;

        public override void Initialize()
        {
            string interop = Path.Combine(Paths.BepInExRootPath, "interop");
            if (!Directory.Exists(interop))
            {
                Log.LogWarning("No interop folder at " + interop + "; nothing to check.");
                return;
            }

            string cache = Path.Combine(Paths.CachePath, "DereliktVR-interop");
            Directory.CreateDirectory(cache);
            CleanUpOldAttempts(interop);

            foreach (string path in Directory.GetFiles(interop, "*.dll"))
            {
                string name = Path.GetFileNameWithoutExtension(path);
                try
                {
                    string cached = Path.Combine(cache, name + ".dll");
                    string stampFile = cached + ".stamp";
                    var info = new FileInfo(path);
                    string stamp = info.Length + ":" + info.LastWriteTimeUtc.Ticks;

                    if (File.Exists(cached) && File.Exists(stampFile) && File.ReadAllText(stampFile) == stamp)
                    {
                        Repaired[name] = cached;
                        continue;
                    }

                    int broken = CountUnresolvedNestedTypes(path);
                    if (broken == 0)
                        continue;

                    Repair(path, cached, interop);
                    int left = CountUnresolvedNestedTypes(cached);
                    if (left != 0)
                    {
                        Log.LogError(name + " still has " + left + " unresolvable nested types after repair; leaving it to BepInEx.");
                        continue;
                    }

                    File.WriteAllText(stampFile, stamp);
                    Repaired[name] = cached;
                    Log.LogInfo("Repaired nested type table of " + name + " (" + broken + " unresolvable nested types).");
                }
                catch (Exception ex)
                {
                    Log.LogError("Could not check or repair " + name + ": " + ex.Message);
                }
            }

            if (Repaired.Count == 0)
            {
                Log.LogInfo("Interop assemblies are healthy.");
                return;
            }

            if (!_hooked)
            {
                _hooked = true;
                AssemblyLoadContext.Default.Resolving += Resolve;
            }

            Log.LogInfo("Serving " + Repaired.Count + " repaired interop assemblies: " + string.Join(", ", Repaired.Keys) + ".");
        }

        static Assembly Resolve(AssemblyLoadContext context, AssemblyName name)
        {
            return name.Name != null && Repaired.TryGetValue(name.Name, out string path)
                ? context.LoadFromAssemblyPath(path)
                : null;
        }

        // Types flagged nested whose declaring type a binary-searching reader cannot find.
        static int CountUnresolvedNestedTypes(string path)
        {
            using var stream = OpenShared(path);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata)
                return 0;

            MetadataReader reader = pe.GetMetadataReader();
            int count = 0;
            foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
            {
                System.Reflection.Metadata.TypeDefinition type = reader.GetTypeDefinition(handle);
                TypeAttributes visibility = type.Attributes & TypeAttributes.VisibilityMask;
                if (visibility >= TypeAttributes.NestedPublic && type.GetDeclaringType().IsNil)
                    count++;
            }

            return count;
        }

        static void Repair(string path, string destination, string interop)
        {
            var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(interop);
            resolver.AddSearchDirectory(Paths.BepInExAssemblyDirectory);

            byte[] bytes;
            using (var stream = OpenShared(path))
            using (var memory = new MemoryStream())
            {
                stream.CopyTo(memory);
                bytes = memory.ToArray();
            }

            string temporary = destination + ".tmp";
            using (var module = CecilModule.ReadModule(new MemoryStream(bytes), new ReaderParameters { AssemblyResolver = resolver }))
                module.Write(temporary);
            if (File.Exists(destination))
                File.Delete(destination);
            File.Move(temporary, destination);
        }

        // An earlier version tried to swap files inside the interop folder.
        static void CleanUpOldAttempts(string interop)
        {
            foreach (string leftover in Directory.GetFiles(interop, "*.dll.fixed"))
            {
                try { File.Delete(leftover); } catch (IOException) { }
            }
        }

        static FileStream OpenShared(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }

        public override void Finalizer()
        {
        }
    }
}
