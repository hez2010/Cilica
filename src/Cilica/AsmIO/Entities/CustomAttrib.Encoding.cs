namespace Cilica.AsmIO;

using System.Reflection.Metadata;

partial class CustomAttrib
{
    private byte[] EncodeBlob()
    {
        var writer = new BlobBuilder();
        writer.WriteUInt16(0x0001); // prolog

        EncodeFixedArgs(writer);
        EncodeNamedArgs(writer);
        return writer.ToArray();
    }

    private void EncodeFixedArgs(BlobBuilder writer)
    {
        for (int i = 1; i < Constructor.ParamSig.Count; i++) {
            EncodeElement(writer, Constructor.ParamSig[i].Type, _fixedArgs[i - 1]);
        }
    }

    private void EncodeNamedArgs(BlobBuilder writer)
    {
        writer.WriteUInt16(checked((ushort)_namedArgs.Length));

        foreach (var arg in _namedArgs) {
            writer.WriteByte((byte)(arg.IsField ? CustomAttributeNamedArgumentKind.Field : CustomAttributeNamedArgumentKind.Property));
            EncodeElementType(writer, arg.Type);
            writer.WriteSerializedString(arg.Name);
            EncodeElement(writer, arg.Type, arg.Value);
        }
    }

    // Named arguments and boxed values both use FieldOrPropType (II.23.3).
    private void EncodeElementType(BlobBuilder writer, TypeDesc type)
    {
        if (type is ArrayType array) {
            writer.WriteByte((byte)SerializationTypeCode.SZArray);
            type = array.ElemType;
        }

        if (type.IsEnum) {
            writer.WriteByte((byte)SerializationTypeCode.Enum);
            writer.WriteSerializedString(SerializeType(type, Resolver.CoreLib));
        } else if (type.Kind is >= TypeKind.Bool and <= TypeKind.String) {
            writer.WriteByte((byte)type.Kind.ToSrmTypeCode());
        } else if (type == PrimType.Object) {
            writer.WriteByte((byte)SerializationTypeCode.TaggedObject);
        } else if (type.IsCorelibType(typeof(Type))) {
            writer.WriteByte((byte)SerializationTypeCode.Type);
        } else {
            throw new NotSupportedException($"Invalid custom attribute argument type '{type}'.");
        }
    }

    private void EncodeElement(BlobBuilder writer, TypeDesc type, object? value)
    {
        if (type == PrimType.Object) {
            if (value is CustomAttributeTypedArgument<TypeDesc> boxed) {
                type = boxed.Type;
                value = boxed.Value;
            } else {
                // A boxed null is represented by a null SerString.
                type = value == null ? PrimType.String : GetBoxedType(value.GetType());
            }
            EncodeElementType(writer, type);
        }
        if (type is ArrayType arrayType) {
            if (value == null) {
                writer.WriteInt32(-1);
                return;
            }
            var array = (Array)value;

            writer.WriteInt32(array.Length);
            foreach (var item in array) {
                EncodeElement(writer, arrayType.ElemType, item);
            }
            return;
        }
        if (type.IsCorelibType(typeof(Type))) {
            writer.WriteSerializedString(value == null ? null : SerializeType((TypeDesc)value, Resolver.CoreLib));
            return;
        }
#pragma warning disable format
        switch (type.Kind) {
            case TypeKind.Bool:   writer.WriteBoolean((bool)value!); break;
            case TypeKind.Char:   writer.WriteUInt16((char)value!); break;
            case TypeKind.SByte:  writer.WriteSByte((sbyte)value!); break;
            case TypeKind.Byte:   writer.WriteByte((byte)value!); break;
            case TypeKind.Int16:  writer.WriteInt16((short)value!); break;
            case TypeKind.UInt16: writer.WriteUInt16((ushort)value!); break;
            case TypeKind.Int32:  writer.WriteInt32((int)value!); break;
            case TypeKind.UInt32: writer.WriteUInt32((uint)value!); break;
            case TypeKind.Int64:  writer.WriteInt64((long)value!); break;
            case TypeKind.UInt64: writer.WriteUInt64((ulong)value!); break;
            case TypeKind.Single: writer.WriteSingle((float)value!); break;
            case TypeKind.Double: writer.WriteDouble((double)value!); break;
            case TypeKind.String: writer.WriteSerializedString((string?)value); break;
            default: throw new NotSupportedException();
        }
#pragma warning restore format
    }

    private ModuleResolver Resolver => ((TypeDefOrSpec)Type).Module.Resolver;

    private TypeDesc GetBoxedType(Type type)
    {
        if (type.IsSZArray) return GetBoxedType(type.GetElementType()!).CreateArray();
        if (type.IsAssignableTo(typeof(TypeDesc))) return Resolver.SysTypes.Type;
        return Resolver.Import(type);
    }
}