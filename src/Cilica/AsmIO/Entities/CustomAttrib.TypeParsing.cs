namespace Cilica.AsmIO;

using System.Reflection.Metadata;

partial class CustomAttrib
{
    public static TypeDesc ParseSerializedType(ModuleDef module, string str)
    {
        if (!TypeName.TryParse(str, out var name)) {
            throw new FormatException($"Invalid serialized type name '{str}'.");
        }
        return Resolve(name);

        TypeDesc Resolve(TypeName type, ModuleDef? genericScope = null)
        {
            if (type.IsSimple) return ResolveDefinition(type, genericScope);
            if (type.IsConstructedGenericType) {
                var def = ResolveDefinition(type.GetGenericTypeDefinition(), genericScope);
                return def.GetSpec([.. type.GetGenericArguments().Select(arg => Resolve(arg, def.Module))]);
            }

            var element = Resolve(type.GetElementType(), genericScope);
            if (type.IsSZArray) return element.CreateArray();
            if (type.IsArray) return new MDArrayType(element, type.GetArrayRank(), [], []);
            return type.IsPointer ? element.CreatePointer() : element.CreateByref();
        }

        TypeDef ResolveDefinition(TypeName type, ModuleDef? genericScope)
        {
            string name = TypeName.Unescape(type.Name);
            TypeDef? def;
            if (type.IsNested) {
                def = ResolveDefinition(type.DeclaringType, genericScope).FindNestedType(name);
            } else {
                string? ns = string.IsNullOrEmpty(type.Namespace) ? null : TypeName.Unescape(type.Namespace);
                // C# leaves types local to the attributed module unqualified even inside an external generic.
                def = type.AssemblyName is { } assembly
                    ? module.Resolver.Resolve(assembly.Name).FindType(ns, name)
                    : module.FindType(ns, name) ?? genericScope?.FindType(ns, name);
            }
            return def ?? throw new FormatException($"Could not find type '{type.FullName}'.");
        }
    }

    public static string SerializeType(TypeDesc type) => SerializeType(type, coreLib: null);

    private static string SerializeType(TypeDesc type, ModuleDef? coreLib)
    {
        var sb = new StringBuilder();
        PrintType(type);
        return sb.ToString();

        // A blob can be attached to any module. Qualify each complete type, including generic arguments.
        void PrintType(TypeDesc type)
        {
            var module = PrintName(type);
            if (coreLib != null) {
                sb.Append(", ").Append((module ?? coreLib).AsmName.FullName);
            }
        }

        ModuleDef? PrintName(TypeDesc type)
        {
            switch (type) {
                case PrimType:
                    sb.Append("System.").Append(type.Name);
                    return null;
                case TypeDef def: {
                    if (def.DeclaringType != null) {
                        PrintName(def.DeclaringType);
                        sb.Append('+');
                    } else if (type.Namespace != null) {
                        PrintEscaped(type.Namespace);
                        sb.Append('.');
                    }
                    PrintEscaped(type.Name);
                    return def.Module;
                }
                case TypeSpec spec: {
                    PrintName(spec.Definition);
                    sb.Append('[');
                    for (int i = 0; i < spec.GenericParams.Count; i++) {
                        if (i != 0) sb.Append(',');
                        if (coreLib != null) sb.Append('[');
                        PrintType(spec.GenericParams[i]);
                        if (coreLib != null) sb.Append(']');
                    }
                    sb.Append(']');
                    return spec.Module;
                }
                case CompoundType compound: {
                    var module = PrintName(compound.ElemType);
                    sb.Append(type switch {
                        ArrayType => "[]",
                        MDArrayType { Rank: 1 } => "[*]",
                        MDArrayType array => $"[{new string(',', array.Rank - 1)}]",
                        ByrefType => "&",
                        PointerType => "*"
                    });
                    return module;
                }
                default: throw new NotSupportedException();
            }
        }

        void PrintEscaped(string str)
        {
            foreach (char ch in str) {
                if (ch is '\\' or '[' or ']' or ',' or '&' or '*' or '+') sb.Append('\\');
                sb.Append(ch);
            }
        }
    }
}