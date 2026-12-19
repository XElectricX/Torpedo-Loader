using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Text.RegularExpressions;

if (args.Length == 0)
{
    Console.WriteLine("Usage:");
    Console.WriteLine("  IlInspector types <regex> [dllPath]");
    Console.WriteLine("  IlInspector type <exactOrRegex> [dllPath]");
    Console.WriteLine("  IlInspector il <typeFullName> <methodName> [dllPath]");
    Console.WriteLine("  IlInspector refs <substring> [dllPath]");
    return 1;
}

string mode = args[0];
string extractedDir = Path.GetFullPath("extracted");
string dllPath = Path.Combine(extractedDir, "Torpedia.dll");

var alc = new InspectorLoadContext(extractedDir);
Assembly asm = alc.LoadFromAssemblyPath(
    mode == "il" && args.Length >= 4 ? Path.GetFullPath(args[3]) :
    mode != "il" && args.Length >= 3 ? Path.GetFullPath(args[2]) : dllPath);

if (mode == "types")
{
    var rx = new Regex(args[1], RegexOptions.IgnoreCase);
    foreach (var t in GetLoadableTypes(asm).OrderBy(t => t.FullName))
    {
        if (t.FullName != null && rx.IsMatch(t.FullName))
        {
            string kind = t.IsInterface ? "interface" : t.IsEnum ? "enum" : t.IsValueType ? "struct" : (t.IsAbstract && t.IsSealed ? "static class" : "class");
            Console.WriteLine($"{kind} {t.FullName}" + (t.BaseType != null && t.BaseType != typeof(object) ? $" : {t.BaseType.FullName}" : ""));
        }
    }
}
else if (mode == "type")
{
    var rx = new Regex(args[1], RegexOptions.IgnoreCase);
    var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
    foreach (var t in GetLoadableTypes(asm).Where(t => t.FullName != null && rx.IsMatch(t.FullName)).OrderBy(t => t.FullName))
    {
        Console.WriteLine($"=== {t.FullName} (Base: {t.BaseType?.FullName}) ===");
        foreach (var f in t.GetFields(flags))
            Console.WriteLine($"  FIELD  {(f.IsStatic ? "static " : "")}{FormatType(f.FieldType)} {f.Name}");
        foreach (var p in t.GetProperties(flags))
            Console.WriteLine($"  PROP   {FormatType(p.PropertyType)} {p.Name} {{ {(p.GetMethod != null ? "get; " : "")}{(p.SetMethod != null ? "set; " : "")}}}");
        foreach (var c in t.GetConstructors(flags))
            Console.WriteLine($"  CTOR   ({string.Join(", ", c.GetParameters().Select(pr => $"{FormatType(pr.ParameterType)} {pr.Name}"))})");
        foreach (var m in t.GetMethods(flags))
        {
            if (m.IsSpecialName) continue;
            string vis = m.IsPublic ? "public" : m.IsFamily ? "protected" : m.IsAssembly ? "internal" : "private";
            string mod = m.IsStatic ? " static" : m.IsVirtual ? " virtual" : "";
            string prms = string.Join(", ", m.GetParameters().Select(pr => $"{FormatType(pr.ParameterType)} {pr.Name}"));
            Console.WriteLine($"  METHOD {vis}{mod} {FormatType(m.ReturnType)} {m.Name}({prms}) [Token=0x{m.MetadataToken:X8}]");
        }
    }
}
else if (mode == "il")
{
    string targetPath = args.Length >= 4 ? Path.GetFullPath(args[3]) : dllPath;
    DumpMethodIl(asm, targetPath, args[1], args[2]);
}
else if (mode == "refs")
{
    string targetPath = args.Length >= 3 ? Path.GetFullPath(args[2]) : dllPath;
    FindRefs(asm, targetPath, args[1]);
}
return 0;

static void FindRefs(Assembly asm, string dllPath, string needle)
{
    var oneByteOps = BuildOpTable(false);
    var twoByteOps = BuildOpTable(true);
    using var fs = File.OpenRead(dllPath);
    using var pe = new PEReader(fs);
    var md = pe.GetMetadataReader();

    foreach (var tdh in md.TypeDefinitions)
    {
        var td = md.GetTypeDefinition(tdh);
        string ns = md.GetString(td.Namespace);
        string tname = md.GetString(td.Name);
        string fullType = string.IsNullOrEmpty(ns) ? tname : $"{ns}.{tname}";

        foreach (var mh in td.GetMethods())
        {
            var mdef = md.GetMethodDefinition(mh);
            if (mdef.RelativeVirtualAddress == 0) continue;
            byte[] il = pe.GetMethodBody(mdef.RelativeVirtualAddress).GetILBytes()!;
            int i = 0;
            while (i < il.Length)
            {
                byte b = il[i++];
                var op = (b == 0xFE) ? twoByteOps[il[i++]] : oneByteOps[b];
                if (op.OperandType is System.Reflection.Emit.OperandType.InlineField
                    or System.Reflection.Emit.OperandType.InlineMethod)
                {
                    int tok = BitConverter.ToInt32(il, i); i += 4;
                    var handle = MetadataTokens.EntityHandle(tok);
                    string? refName = null;
                    if (handle.Kind == HandleKind.FieldDefinition)
                    {
                        var fd = md.GetFieldDefinition((FieldDefinitionHandle)handle);
                        var dt = md.GetTypeDefinition(fd.GetDeclaringType());
                        refName = $"{md.GetString(dt.Namespace)}.{md.GetString(dt.Name)}.{md.GetString(fd.Name)}";
                    }
                    else if (handle.Kind == HandleKind.MethodDefinition)
                    {
                        var rmd = md.GetMethodDefinition((MethodDefinitionHandle)handle);
                        var dt = md.GetTypeDefinition(rmd.GetDeclaringType());
                        refName = $"{md.GetString(dt.Namespace)}.{md.GetString(dt.Name)}.{md.GetString(rmd.Name)}";
                    }
                    else if (handle.Kind == HandleKind.MemberReference)
                    {
                        var mr = md.GetMemberReference((MemberReferenceHandle)handle);
                        refName = md.GetString(mr.Name);
                    }
                    if (refName != null && refName.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine($"{fullType}.{md.GetString(mdef.Name)} -> {refName} (IL_{i - 5:X4})");
                    }
                }
                else
                {
                    i += OperandLength(op.OperandType, il, i);
                }
            }
        }
    }
}

static System.Reflection.Emit.OpCode[] BuildOpTable(bool twoByte)
{
    var table = new System.Reflection.Emit.OpCode[256];
    foreach (var f in typeof(System.Reflection.Emit.OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
    {
        if (f.GetValue(null) is System.Reflection.Emit.OpCode op)
        {
            ushort v = (ushort)op.Value;
            if (!twoByte && v < 0x100) table[v] = op;
            else if (twoByte && (v & 0xFF00) == 0xFE00) table[v & 0xFF] = op;
        }
    }
    return table;
}

static int OperandLength(System.Reflection.Emit.OperandType t, byte[] il, int pos) => t switch
{
    System.Reflection.Emit.OperandType.InlineNone => 0,
    System.Reflection.Emit.OperandType.ShortInlineBrTarget or System.Reflection.Emit.OperandType.ShortInlineI or System.Reflection.Emit.OperandType.ShortInlineVar => 1,
    System.Reflection.Emit.OperandType.InlineVar => 2,
    System.Reflection.Emit.OperandType.InlineBrTarget or System.Reflection.Emit.OperandType.InlineI or System.Reflection.Emit.OperandType.ShortInlineR or System.Reflection.Emit.OperandType.InlineString or System.Reflection.Emit.OperandType.InlineType or System.Reflection.Emit.OperandType.InlineTok or System.Reflection.Emit.OperandType.InlineSig => 4,
    System.Reflection.Emit.OperandType.InlineI8 or System.Reflection.Emit.OperandType.InlineR => 8,
    System.Reflection.Emit.OperandType.InlineSwitch => 4 + BitConverter.ToInt32(il, pos) * 4,
    _ => 0,
};

static IEnumerable<Type> GetLoadableTypes(Assembly a)
{
    try { return a.GetTypes(); }
    catch (ReflectionTypeLoadException ex) { return ex.Types.Where(t => t != null)!; }
}

static string FormatType(Type t)
{
    if (!t.IsGenericType) return t.Name;
    string baseName = t.Name.Split('`')[0];
    return $"{baseName}<{string.Join(", ", t.GetGenericArguments().Select(FormatType))}>";
}

static void DumpMethodIl(Assembly asm, string dllPath, string typeName, string methodName)
{
    var t = asm.GetType(typeName, throwOnError: true)!;
    var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
    using var fs = File.OpenRead(dllPath);
    using var pe = new PEReader(fs);
    var md = pe.GetMetadataReader();

    var methods = methodName == ".ctor" || methodName == ".cctor"
        ? t.GetConstructors(flags).Cast<MethodBase>().Where(m => m.Name == methodName)
        : t.GetMethods(flags).Cast<MethodBase>().Where(m => m.Name.Equals(methodName, StringComparison.OrdinalIgnoreCase));

    foreach (var m in methods)
    {
        Console.WriteLine($"--- IL for {t.FullName}.{m.Name}({string.Join(", ", m.GetParameters().Select(p => $"{FormatType(p.ParameterType)} {p.Name}"))}) ---");
        var handle = (MethodDefinitionHandle)MetadataTokens.EntityHandle(m.MetadataToken);
        var mdef = md.GetMethodDefinition(handle);
        if (mdef.RelativeVirtualAddress == 0) { Console.WriteLine("  (no body)"); continue; }
        var body = pe.GetMethodBody(mdef.RelativeVirtualAddress);
        var il = body.GetILBytes()!;
        DisassembleIl(il, md, m.Module);
    }
}

static void DisassembleIl(byte[] il, MetadataReader md, Module mod)
{
    var oneByte = new OpCode[256];
    var twoByte = new OpCode[256];
    foreach (var f in typeof(System.Reflection.Emit.OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
    {
        if (f.GetValue(null) is System.Reflection.Emit.OpCode op)
        {
            ushort v = (ushort)op.Value;
            if (v < 0x100) oneByte[v] = new OpCode(op);
            else if ((v & 0xFF00) == 0xFE00) twoByte[v & 0xFF] = new OpCode(op);
        }
    }

    int i = 0;
    while (i < il.Length)
    {
        int offset = i;
        byte b = il[i++];
        System.Reflection.Emit.OpCode op = (b == 0xFE) ? twoByte[il[i++]].Inner : oneByte[b].Inner;
        string arg = "";
        switch (op.OperandType)
        {
            case System.Reflection.Emit.OperandType.InlineNone:
                break;
            case System.Reflection.Emit.OperandType.ShortInlineBrTarget:
                sbyte sb = (sbyte)il[i++];
                arg = $"IL_{(i + sb):X4}";
                break;
            case System.Reflection.Emit.OperandType.InlineBrTarget:
                int br = BitConverter.ToInt32(il, i); i += 4;
                arg = $"IL_{(i + br):X4}";
                break;
            case System.Reflection.Emit.OperandType.ShortInlineI:
            case System.Reflection.Emit.OperandType.ShortInlineVar:
                arg = il[i++].ToString();
                break;
            case System.Reflection.Emit.OperandType.InlineVar:
                arg = BitConverter.ToUInt16(il, i).ToString(); i += 2;
                break;
            case System.Reflection.Emit.OperandType.InlineI:
                arg = BitConverter.ToInt32(il, i).ToString(); i += 4;
                break;
            case System.Reflection.Emit.OperandType.InlineI8:
                arg = BitConverter.ToInt64(il, i).ToString(); i += 8;
                break;
            case System.Reflection.Emit.OperandType.ShortInlineR:
                arg = BitConverter.ToSingle(il, i).ToString(); i += 4;
                break;
            case System.Reflection.Emit.OperandType.InlineR:
                arg = BitConverter.ToDouble(il, i).ToString(); i += 8;
                break;
            case System.Reflection.Emit.OperandType.InlineString:
                int strTok = BitConverter.ToInt32(il, i); i += 4;
                string s = md.GetUserString(MetadataTokens.UserStringHandle(strTok));
                arg = $"\"{s.Replace("\n", "\\n").Replace("\r", "\\r")}\"";
                break;
            case System.Reflection.Emit.OperandType.InlineSwitch:
                int count = BitConverter.ToInt32(il, i); i += 4;
                int baseOff = i + count * 4;
                var targets = new List<string>();
                for (int c = 0; c < count; c++) { targets.Add($"IL_{(baseOff + BitConverter.ToInt32(il, i)):X4}"); i += 4; }
                arg = $"({string.Join(", ", targets)})";
                break;
            case System.Reflection.Emit.OperandType.InlineMethod:
            case System.Reflection.Emit.OperandType.InlineField:
            case System.Reflection.Emit.OperandType.InlineType:
            case System.Reflection.Emit.OperandType.InlineTok:
            case System.Reflection.Emit.OperandType.InlineSig:
                int tok = BitConverter.ToInt32(il, i); i += 4;
                arg = ResolveToken(mod, tok);
                break;
        }
        Console.WriteLine($"  IL_{offset:X4}: {op.Name,-14} {arg}");
    }
}

static string ResolveToken(Module mod, int tok)
{
    try
    {
        int table = (tok >> 24) & 0xFF;
        if (table == 0x04) { var f = mod.ResolveField(tok); return $"{f?.DeclaringType?.FullName}.{f?.Name}"; }
        if (table == 0x02 || table == 0x01 || table == 0x1B) { var t = mod.ResolveType(tok); return t.FullName ?? t.Name; }
        if (table == 0x06 || table == 0x2B) { var m = mod.ResolveMethod(tok); return $"{m?.DeclaringType?.FullName}.{m?.Name}()"; }
        if (table == 0x0A)
        {
            var mi = mod.ResolveMember(tok);
            return $"{mi?.DeclaringType?.FullName}.{mi?.Name}";
        }
    }
    catch { }
    return $"0x{tok:X8}";
}

readonly record struct OpCode(System.Reflection.Emit.OpCode Inner);

sealed class InspectorLoadContext(string dir) : AssemblyLoadContext(isCollectible: true)
{
    protected override Assembly? Load(AssemblyName assemblyName)
    {
        string candidate = Path.Combine(dir, $"{assemblyName.Name}.dll");
        if (File.Exists(candidate))
            return LoadFromAssemblyPath(candidate);
        return null;
    }
}

