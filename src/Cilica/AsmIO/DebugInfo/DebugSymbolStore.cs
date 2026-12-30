namespace Cilica.AsmIO;

using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

// https://github.com/dotnet/runtime/blob/main/docs/design/specs/PortablePdb-Metadata.md
public partial class DebugSymbolStore(ModuleDef module) : IDisposable
{
    public ModuleDef Module { get; } = module;

    readonly Dictionary<MethodDef, MethodDebugSymbols?> _methodSymbols = new();
    bool _disposed;

    protected void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public virtual void Dispose()
    {
        _disposed = true;
        _methodSymbols.Clear();
    }

    public virtual MethodDebugSymbols? GetMethodSymbols(MethodDef method)
    {
        ThrowIfDisposed();
        Ensure.That(method.Module == Module);
        return _methodSymbols.TryGetValue(method, out var symbols) ? symbols : LoadMethodSymbols(method);
    }

    internal virtual MethodDebugSymbols? LoadMethodSymbols(MethodDef method) => null;

    public void SetMethodSymbols(MethodDef method, MethodDebugSymbols? symbols)
    {
        ThrowIfDisposed();
        // Clearing symbols after code generation must not reload scopes for the old IL.
        _methodSymbols[method] = symbols;
    }

    /// <summary> Scans for all documents associated with the current debug symbols. </summary>
    public virtual IReadOnlyCollection<DebugSourceDocument> GetDocuments()
    {
        ThrowIfDisposed();
        var set = new HashSet<DebugSourceDocument>();

        foreach (var method in _methodSymbols.Values) {
            if (method == null) continue;
            if (method.Document != null) {
                set.Add(method.Document);
            }

            foreach (var sp in method.SequencePoints) {
                if (sp.Document != null) {
                    set.Add(sp.Document);
                }
            }
        }

        return set;
    }
}

internal partial class PortablePdbSymbolStore : DebugSymbolStore
{
    readonly MetadataReader _reader;
    readonly MetadataReaderProvider _provider;
    readonly DebugSourceDocument[] _documents;

    public PortablePdbSymbolStore(ModuleDef module, MetadataReaderProvider provider)
        : base(module)
    {
        _provider = provider;
        var reader = _reader = provider.GetMetadataReader();

        _documents = new DebugSourceDocument[reader.Documents.Count];
        int idx = 0;

        foreach (var handle in reader.Documents) {
            var doc = reader.GetDocument(handle);

            _documents[idx++] = new DebugSourceDocument() {
                Name = reader.GetString(doc.Name),
                Hash = reader.GetBlobBytes(doc.Hash),
                Language = reader.GetGuid(doc.Language),
                HashAlgorithm = reader.GetGuid(doc.HashAlgorithm)
            };
        }
    }

    public override void Dispose()
    {
        base.Dispose();
        _provider.Dispose();
    }

    internal override MethodDebugSymbols? LoadMethodSymbols(MethodDef method)
    {
        if (method._handle.IsNil) return null;

        var info = _reader.GetMethodDebugInformation(method._handle);
        var scopes = _reader.GetLocalScopes(method._handle);
        if (info.Document.IsNil && info.SequencePointsBlob.IsNil && scopes.Count == 0) {
            return null;
        }

        var symbols = new MethodDebugSymbols() {
            Document = GetDocument(info.Document),
            StateMachineKickoffMethod =
                method.Name == "MoveNext" && info.GetStateMachineKickoffMethod() is { IsNil: false } smkHandle
                    ? Module._loader!.GetMethod(smkHandle) : null
        };

        foreach (var sp in info.GetSequencePoints()) {
            symbols.SequencePoints.Add(new SequencePoint() {
                Document = GetDocument(sp.Document)!,
                Offset = sp.Offset,
                StartLine = sp.StartLine,
                EndLine = sp.EndLine,
                StartColumn = (ushort)sp.StartColumn,
                EndColumn = (ushort)sp.EndColumn,
            });
        }

        foreach (var scopeHandle in scopes) {
            var scope = _reader.GetLocalScope(scopeHandle);
            var localScope = new DebugLocalScope() { StartOffset = scope.StartOffset, EndOffset = scope.EndOffset };
            foreach (var variableHandle in scope.GetLocalVariables()) {
                var variable = _reader.GetLocalVariable(variableHandle);
                localScope.Variables.Add(new(variable.Index, _reader.GetString(variable.Name), variable.Attributes));
            }
            symbols.LocalScopes.Add(localScope);
        }

        SetMethodSymbols(method, symbols);
        return symbols;
    }

    public override IReadOnlyCollection<DebugSourceDocument> GetDocuments()
    {
        var docs = (HashSet<DebugSourceDocument>)base.GetDocuments();

        if (docs.Count == 0) {
            return _documents;
        }
        docs.UnionWith(_documents);
        return docs;
    }

    private DebugSourceDocument? GetDocument(DocumentHandle handle)
    {
        return handle.IsNil ? null : _documents[MetadataTokens.GetRowNumber(handle) - 1];
    }
}
