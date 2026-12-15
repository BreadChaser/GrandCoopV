// Lists every type and member a Grand Coop V assembly binds to in one family of referenced
// assemblies (RageCoop by default) and reports the ones a given build does not define.
// Assemblies that RageCoop embeds with Costura (e.g. LemonUI) are read from inside its DLLs.
// Reflection lookups in Platform/RageCoopBridge.cs are not covered: the bridge logs those at runtime.
//
// Usage: ragecoop-compat [--asm <prefix>] <our.dll> <ragecoop-dir> [<ragecoop-dir>...]
//        ragecoop-compat [--asm <prefix>] --dump <ragecoop-dir>...
// --asm picks the referenced assemblies to check (default "RageCoop.", e.g. "ScriptHookVDotNet").
// Exit code 1 when any reference is missing.
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace GrandCoopV.RageCoopCompat
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine("usage: ragecoop-compat <our.dll> <ragecoop-dir>...  |  ragecoop-compat --dump <ragecoop-dir>...");
                return 2;
            }
            string prefix = "RageCoop.";
            if (args[0] == "--asm" && args.Length > 3)
            {
                prefix = args[1];
                args = args.Skip(2).ToArray();
            }
            SigNames.AssemblyPrefix = prefix;
            bool dump = args[0] == "--dump";
            var defined = new HashSet<string>(StringComparer.Ordinal);
            foreach (string dir in args.Skip(1).Where(a => a != "--dump"))
            {
                foreach (string dll in Directory.GetFiles(dir, "*.dll", SearchOption.AllDirectories))
                {
                    foreach (byte[] image in AssemblyImages(dll, prefix))
                    {
                        CollectDefinitions(image, defined);
                    }
                }
            }
            if (defined.Count == 0)
            {
                Console.Error.WriteLine("no " + prefix + "* assembly found");
                return 2;
            }
            if (dump)
            {
                foreach (string d in defined.OrderBy(x => x, StringComparer.Ordinal)) Console.WriteLine(d);
                return 0;
            }
            List<string> used = CollectReferences(args[0]);
            List<string> missing = used.Where(u => !defined.Contains(u)).ToList();
            Console.WriteLine($"{Path.GetFileName(args[0])}: {used.Count} {prefix}* references, {missing.Count} missing");
            foreach (string m in missing) Console.WriteLine("  MISSING " + m);
            return missing.Count == 0 ? 0 : 1;
        }

        // The DLL itself when its assembly name starts with prefix, plus any matching
        // Costura-embedded assembly ("costura.<name>.dll[.compressed]").
        private static IEnumerable<byte[]> AssemblyImages(string path, string prefix)
        {
            byte[] file = File.ReadAllBytes(path);
            var found = new List<byte[]>();
            using (var pe = new PEReader(new MemoryStream(file)))
            {
                if (!pe.HasMetadata) return found;
                MetadataReader md = pe.GetMetadataReader();
                if (md.IsAssembly && md.GetString(md.GetAssemblyDefinition().Name).StartsWith(prefix, StringComparison.Ordinal))
                    found.Add(file);
                string costura = "costura." + prefix.ToLowerInvariant();
                int rva = pe.PEHeaders.CorHeader.ResourcesDirectory.RelativeVirtualAddress;
                foreach (ManifestResourceHandle rh in md.ManifestResources)
                {
                    ManifestResource res = md.GetManifestResource(rh);
                    string name = md.GetString(res.Name);
                    if (!res.Implementation.IsNil || !name.StartsWith(costura, StringComparison.Ordinal) || !name.Contains(".dll")) continue;
                    BlobReader blob = pe.GetSectionData(rva).GetReader();
                    blob.Offset = (int)res.Offset;
                    byte[] data = blob.ReadBytes(blob.ReadInt32());
                    if (name.EndsWith(".compressed", StringComparison.Ordinal))
                    {
                        using var inflate = new DeflateStream(new MemoryStream(data), CompressionMode.Decompress);
                        using var raw = new MemoryStream();
                        inflate.CopyTo(raw);
                        data = raw.ToArray();
                    }
                    found.Add(data);
                }
            }
            return found;
        }

        private static void CollectDefinitions(byte[] image, HashSet<string> defined)
        {
            using var pe = new PEReader(new MemoryStream(image));
            if (!pe.HasMetadata) return;
            MetadataReader md = pe.GetMetadataReader();
            var sig = new SigNames(md);
            foreach (TypeDefinitionHandle th in md.TypeDefinitions)
            {
                TypeDefinition td = md.GetTypeDefinition(th);
                string type = sig.TypeDefName(th);
                defined.Add("T " + type);
                foreach (MethodDefinitionHandle mh in td.GetMethods())
                {
                    MethodDefinition m = md.GetMethodDefinition(mh);
                    var s = m.DecodeSignature(sig, null);
                    defined.Add("M " + type + "::" + md.GetString(m.Name) + Format(s));
                }
                foreach (FieldDefinitionHandle fh in td.GetFields())
                {
                    FieldDefinition f = md.GetFieldDefinition(fh);
                    defined.Add("F " + type + "::" + md.GetString(f.Name) + " : " + f.DecodeSignature(sig, null));
                }
            }
        }

        private static List<string> CollectReferences(string path)
        {
            using var pe = new PEReader(File.OpenRead(path));
            MetadataReader md = pe.GetMetadataReader();
            var sig = new SigNames(md);
            var used = new SortedSet<string>(StringComparer.Ordinal);
            foreach (TypeReferenceHandle th in md.TypeReferences)
            {
                if (sig.IsRageCoop(th)) used.Add("T " + sig.TypeRefName(th));
            }
            foreach (MemberReferenceHandle mh in md.MemberReferences)
            {
                MemberReference mr = md.GetMemberReference(mh);
                if (mr.Parent.Kind != HandleKind.TypeReference) continue; // generic instantiations: covered by their type refs
                var parent = (TypeReferenceHandle)mr.Parent;
                if (!sig.IsRageCoop(parent)) continue;
                string owner = sig.TypeRefName(parent);
                string name = md.GetString(mr.Name);
                if (mr.GetKind() == MemberReferenceKind.Method)
                    used.Add("M " + owner + "::" + name + Format(mr.DecodeMethodSignature(sig, null)));
                else
                    used.Add("F " + owner + "::" + name + " : " + mr.DecodeFieldSignature(sig, null));
            }
            return used.ToList();
        }

        private static string Format(MethodSignature<string> s) =>
            "(" + string.Join(",", s.ParameterTypes) + ") : " + s.ReturnType;
    }

    // Renders signature types as plain names so references and definitions compare as strings.
    internal sealed class SigNames : ISignatureTypeProvider<string, object>
    {
        public static string AssemblyPrefix = "RageCoop.";
        private readonly MetadataReader _md;
        public SigNames(MetadataReader md) { _md = md; }

        public bool IsRageCoop(TypeReferenceHandle h)
        {
            TypeReference tr = _md.GetTypeReference(h);
            while (tr.ResolutionScope.Kind == HandleKind.TypeReference)
                tr = _md.GetTypeReference((TypeReferenceHandle)tr.ResolutionScope);
            if (tr.ResolutionScope.Kind != HandleKind.AssemblyReference) return false;
            string asm = _md.GetString(_md.GetAssemblyReference((AssemblyReferenceHandle)tr.ResolutionScope).Name);
            return asm.StartsWith(AssemblyPrefix, StringComparison.Ordinal);
        }

        public string TypeRefName(TypeReferenceHandle h)
        {
            TypeReference tr = _md.GetTypeReference(h);
            string name = _md.GetString(tr.Name);
            if (tr.ResolutionScope.Kind == HandleKind.TypeReference)
                return TypeRefName((TypeReferenceHandle)tr.ResolutionScope) + "/" + name;
            string ns = _md.GetString(tr.Namespace);
            return ns.Length == 0 ? name : ns + "." + name;
        }

        public string TypeDefName(TypeDefinitionHandle h)
        {
            TypeDefinition td = _md.GetTypeDefinition(h);
            string name = _md.GetString(td.Name);
            TypeDefinitionHandle outer = td.GetDeclaringType();
            if (!outer.IsNil) return TypeDefName(outer) + "/" + name;
            string ns = _md.GetString(td.Namespace);
            return ns.Length == 0 ? name : ns + "." + name;
        }

        public string GetPrimitiveType(PrimitiveTypeCode t) => t.ToString();
        public string GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle h, byte k) => TypeDefName(h);
        public string GetTypeFromReference(MetadataReader r, TypeReferenceHandle h, byte k) => TypeRefName(h);
        public string GetTypeFromSpecification(MetadataReader r, object c, TypeSpecificationHandle h, byte k) =>
            r.GetTypeSpecification(h).DecodeSignature(this, c);
        public string GetSZArrayType(string e) => e + "[]";
        public string GetArrayType(string e, ArrayShape s) => e + "[" + new string(',', s.Rank - 1) + "]";
        public string GetByReferenceType(string e) => e + "&";
        public string GetPointerType(string e) => e + "*";
        public string GetPinnedType(string e) => e;
        public string GetGenericInstantiation(string g, ImmutableArray<string> a) => g + "<" + string.Join(",", a) + ">";
        public string GetGenericMethodParameter(object c, int i) => "!!" + i;
        public string GetGenericTypeParameter(object c, int i) => "!" + i;
        public string GetFunctionPointerType(MethodSignature<string> s) => "fnptr";
        public string GetModifiedType(string m, string u, bool req) => u;
    }
}
