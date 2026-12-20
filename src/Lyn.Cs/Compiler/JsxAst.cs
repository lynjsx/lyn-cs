namespace Lyn.Compiler;

public abstract class JsxNode
{
    public int Line { get; }
    protected JsxNode(int line) => Line = line;
}

public sealed class JsxText : JsxNode
{
    public string Text { get; }
    public JsxText(string text, int line = 1) : base(line) => Text = text;
}

public sealed class JsxExpr : JsxNode
{
    public string Code { get; }
    public JsxExpr(string code, int line) : base(line) => Code = code;
}

public sealed class JsxFragment : JsxNode
{
    public List<JsxNode> Children { get; }
    public JsxFragment(List<JsxNode> children, int line) : base(line) => Children = children;
}

public sealed class JsxAttr
{
    public string Name { get; }
    /// <summary>"string", "expr", or "bool"</summary>
    public string Kind { get; }
    public string Value { get; }

    /// <summary>Where an "expr" value stands in the source.</summary>
    internal sealed record Place(int From, int To, int Line);
    internal Place? At { get; init; }

    public JsxAttr(string name, string kind, string value)
    {
        Name = name;
        Kind = kind;
        Value = value;
    }
}

public sealed class JsxElement : JsxNode
{
    public string Tag { get; }
    public List<JsxAttr> Attrs { get; }
    public List<JsxNode> Children { get; }

    public JsxElement(string tag, List<JsxAttr> attrs, List<JsxNode> children, int line) : base(line)
    {
        Tag = tag;
        Attrs = attrs;
        Children = children;
    }
}

public sealed class JsxComponent : JsxNode
{
    public string Name { get; }
    public List<JsxAttr> Attrs { get; }
    public List<JsxNode> Children { get; }

    public JsxComponent(string name, List<JsxAttr> attrs, List<JsxNode> children, int line) : base(line)
    {
        Name = name;
        Attrs = attrs;
        Children = children;
    }
}
