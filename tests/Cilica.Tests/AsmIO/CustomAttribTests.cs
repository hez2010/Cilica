namespace Cilica.Tests.AsmIO;

using System.Reflection;

using Cilica.AsmIO;

using Mode = CustomAttribTests.Settings<int>.Mode;

[Collection("ModuleResolver")]
public class CustomAttribTests
{
    readonly ModuleResolver _modResolver;

    public CustomAttribTests(ModuleResolverFixture mrf)
    {
        _modResolver = mrf.Resolver;
    }

    CustomAttrib ReadAttribute()
    {
        var type = _modResolver.Resolve("TestAsm").FindType(null, "CustomAttribs")!;
        return type.Methods.Single(m => m.Name == "DecodeCase1").GetCustomAttribs().Single();
    }

    [Fact]
    public void DecodeCase1() => CheckArguments(_modResolver, ReadAttribute());

    [Fact]
    public void UnqualifiedGenericArgumentsCanReferToLocalAndCoreTypes()
    {
        var module = _modResolver.Resolve("TestAsm");
        var type = CustomAttrib.ParseSerializedType(module,
            "System.Collections.Generic.Dictionary`2[System.String,CustomAttribs[]], System.Private.CoreLib");

        var local = module.FindType(null, "CustomAttribs")!;
        var dictionary = _modResolver.Import(typeof(Dictionary<,>));
        Assert.Equal(dictionary.GetSpec([_modResolver.SysTypes.String, local.CreateArray()]), type);
    }

    [Fact]
    public void NestedArgumentResolvesInGenericTypeAssembly()
    {
        var module = _modResolver.Resolve("TestAsm");
        var type = CustomAttrib.ParseSerializedType(module,
            $"{typeof(Settings<>).FullName}[{typeof(OptionsAttribute).FullName}], Cilica.Tests");

        Assert.Equal(_modResolver.Import(typeof(Settings<OptionsAttribute>)), type);
    }

    [Fact]
    public void ReencodeDecodedArguments()
    {
        var original = ReadAttribute();
        var copy = new CustomAttrib(original.Constructor, original.Args, original.Properties);

        using var reader = new ModuleResolver();
        var decoded = SaveAndReload(copy, reader, nameof(ReencodeDecodedArguments));
        CheckArguments(reader, decoded);
    }

    CustomAttrib SaveAndReload(CustomAttrib attrib, ModuleResolver reader, string name)
    {
        var module = _modResolver.Create(name);
        module.GetCustomAttribs(forAssembly: true).Add(attrib);
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, module.ModName);
        module.Save(path, savePdb: false);
        reader.AddTrustedSearchPaths();
        return Assert.Single(reader.Load(path).GetCustomAttribs(forAssembly: true));
    }

    static void CheckArguments(ModuleResolver resolver, CustomAttrib attrib)
    {
        var sys = resolver.SysTypes;
        var type = resolver.Resolve("TestAsm").FindType(null, "CustomAttribs")!;
        Assert.Equal(type, ((TypeDef)attrib.Type).DeclaringType);
        Assert.Equal(5, attrib.Args.Length);
        Assert.Equal(9, attrib.Properties.Length);

        Assert.Equal(45, attrib.Args[0]);
        Assert.Equal("CtorStr", attrib.Args[1]);
        Assert.Equal(sys.String, attrib.Args[2]);
        Assert.Equal(new int[] { 1, 2, 3 }, (int[]?)attrib.Args[3]);
        Assert.Equal(150, attrib.Args[4]);

        var listEnumeratorArray = resolver.Import(typeof(List<string>.Enumerator)).CreateArray();

        CheckNamed("F_Type", sys.Type, sys.Int32);
        CheckNamed("F_Int", PrimType.Int32, 550);
        CheckNamed("F_Str", PrimType.String, "lorem");
        CheckNamed("F_Enum", resolver.Import(typeof(DayOfWeek)), (int)DayOfWeek.Friday);
        CheckNamed("F_ByteArr", PrimType.Byte.CreateArray(), new byte[] { 1, 2, 3, 255 });
        CheckNamed("F_StrArr", PrimType.String.CreateArray(), new string[] { "ipsum", "dolor" });
        CheckNamed("F_TypeArr", sys.Type.CreateArray(), new TypeDesc[] { sys.Int32, sys.String, listEnumeratorArray });
        CheckNamed("F_Boxed", PrimType.Object, 54.0);
        CheckNamed("P_Long", PrimType.Int64, 0xCAFE_1234L, isField: false);

        void CheckNamed(string name, TypeDesc type, object? value, bool isField = true)
        {
            var prop = attrib.GetProperty(name)!;
            Assert.Equal(name, prop.Name);
            Assert.Equal(isField, prop.IsField);
            Assert.Equal(type, prop.Type);
            Assert.Equal(value, prop.Value);
        }
    }

    public class Settings<T>
    {
        public enum Mode : byte { First, Last = 255 }
    }

    public sealed class OptionsAttribute : Attribute
    {
        public Mode[]? Modes;
        public Type? Target { get; set; } = typeof(void);
        public object?[]? Values { get; set; }
    }

    [Fact]
    public void RuntimeReadsNamedFieldsAndProperties()
    {
        var ctor = _modResolver.Import(typeof(OptionsAttribute)).FindMethod(".ctor");
        var modes = _modResolver.Import(typeof(Mode)).CreateArray();
        var target = new MDArrayType(_modResolver.Import(typeof(Dictionary<string, Mode>)), 2, [], []);
        object?[] values = [true, "text", null, PrimType.Int32, target, Mode.Last, new Mode[] { Mode.First }, new int[] { 3, 5 }];
        var attrib = new CustomAttrib(ctor, namedArgs: [
            new() { Name = nameof(OptionsAttribute.Modes), IsField = true, Type = modes, Value = new byte[] { 0, 255 } },
            new() { Name = nameof(OptionsAttribute.Target), IsField = false, Type = _modResolver.SysTypes.Type, Value = null },
            new() { Name = nameof(OptionsAttribute.Values), IsField = false, Type = PrimType.Object.CreateArray(), Value = values }
        ]);

        using var reader = new ModuleResolver();
        var decoded = SaveAndReload(attrib, reader, nameof(RuntimeReadsNamedFieldsAndProperties));
        var module = reader.Create("OptionsCopy");
        module.GetCustomAttribs(forAssembly: true).Add(new CustomAttrib(decoded.Constructor, decoded.Args, decoded.Properties));
        using var stream = new MemoryStream();
        module.Save(stream, null, module.ModName);
        var options = Assembly.Load(stream.ToArray()).GetCustomAttribute<OptionsAttribute>()!;
        Assert.Equal([Mode.First, Mode.Last], options.Modes);
        Assert.Null(options.Target);
        Assert.Equal([true, "text", null, typeof(int), typeof(Dictionary<string, Mode>[,]),
            Mode.Last, new Mode[] { Mode.First }, new int[] { 3, 5 }], options.Values);
    }
}