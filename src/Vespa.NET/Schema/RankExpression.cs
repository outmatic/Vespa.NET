using System.Globalization;
using Vespa.Models;

namespace Vespa.Schema;

/// <summary>A Vespa ranking expression composed from rank features and arithmetic.</summary>
public sealed class RankExpression
{
    private readonly string _text;
    private readonly Form _form;

    private enum Form { Reference, Raw, Computed }

    private RankExpression(string text, Form form = Form.Reference) => (_text, _form) = (text, form);

    /// <summary>Uses a native Vespa ranking expression. Vespa validates it during deployment.</summary>
    public static RankExpression Raw(string expression)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);

        return new RankExpression(expression, Form.Raw);
    }

    /// <summary>References the value of an attribute field.</summary>
    public static RankExpression Attribute(string field) =>
        new($"attribute({ValidatePath(field, nameof(field))})");

    /// <summary>Scores the given indexed string field, which must enable BM25.</summary>
    public static RankExpression Bm25(string field) => new($"bm25({ValidatePath(field, nameof(field))})");

    /// <summary>Scores vector proximity for a nearest-neighbor query on the given field.</summary>
    public static RankExpression Closeness(string field) =>
        new($"closeness(field, {ValidatePath(field, nameof(field))})");

    /// <summary>Returns the nearest-neighbor distance for the given vector field.</summary>
    public static RankExpression Distance(string field) =>
        new($"distance(field, {ValidatePath(field, nameof(field))})");

    /// <summary>Linearly normalizes a rank feature or named function over the hits reranked in global phase.</summary>
    public static RankExpression NormalizeLinear(RankExpression feature)
    {
        ArgumentNullException.ThrowIfNull(feature);
        feature.RequireFeature(nameof(feature));

        return ComposeCall("normalize_linear", [feature], Form.Computed);
    }

    /// <summary>Computes the reciprocal rank of a feature or named function in global phase.</summary>
    /// <param name="feature">The feature or named function used to order the hits.</param>
    /// <param name="k">A finite numeric constant. If omitted, Vespa uses 60.</param>
    public static RankExpression ReciprocalRank(RankExpression feature, double? k = null)
    {
        ArgumentNullException.ThrowIfNull(feature);
        feature.RequireFeature(nameof(feature));
        if (k is not { } constant)
            return ComposeCall("reciprocal_rank", [feature], Form.Computed);
        if (!double.IsFinite(constant))
            throw new ArgumentOutOfRangeException(nameof(k), k, "The reciprocal-rank constant must be finite.");

        return ComposeCall("reciprocal_rank", [feature, constant], Form.Computed);
    }

    /// <summary>Sums the Vespa reciprocal ranks of two or more features or named functions in global phase.</summary>
    public static RankExpression ReciprocalRankFusion(params RankExpression[] features)
    {
        ArgumentNullException.ThrowIfNull(features);
        if (features.Length < 2)
            throw new ArgumentException("Reciprocal rank fusion requires at least two features.", nameof(features));
        RequireFeatures(features);

        return ComposeCall("reciprocal_rank_fusion", features, Form.Computed);
    }

    /// <summary>References a query input.</summary>
    public static RankExpression Query(string name) => new($"query({ValidatePath(name, nameof(name))})");

    /// <summary>References a function parameter or a rank feature without arguments.</summary>
    public static RankExpression Reference(string name) => new(ValidateIdentifier(name, nameof(name)));

    /// <summary>Calls a ranking function with the given arguments.</summary>
    public static RankExpression Call(string name, params RankExpression[] arguments)
    {
        ValidateIdentifier(name, nameof(name));
        ArgumentNullException.ThrowIfNull(arguments);
        if (Array.IndexOf(arguments, null) >= 0)
            throw new ArgumentException("Function arguments cannot be null.", nameof(arguments));

        return ComposeCall(name, arguments, Form.Reference);
    }

    /// <summary>Converts a finite number to a ranking literal.</summary>
    public static implicit operator RankExpression(double value)
    {
        if (!double.IsFinite(value))
            throw new ArgumentOutOfRangeException(nameof(value), value, "A ranking literal must be finite.");

        return new RankExpression(value.ToString("R", CultureInfo.InvariantCulture), Form.Computed);
    }

    /// <summary>Adds two ranking expressions.</summary>
    public static RankExpression operator +(RankExpression left, RankExpression right) => Binary(left, "+", right);

    /// <summary>Subtracts two ranking expressions.</summary>
    public static RankExpression operator -(RankExpression left, RankExpression right) => Binary(left, "-", right);

    /// <summary>Multiplies two ranking expressions.</summary>
    public static RankExpression operator *(RankExpression left, RankExpression right) => Binary(left, "*", right);

    /// <summary>Divides two ranking expressions.</summary>
    public static RankExpression operator /(RankExpression left, RankExpression right) => Binary(left, "/", right);

    /// <summary>Returns the native Vespa ranking expression.</summary>
    public override string ToString() => _text;

    private static RankExpression Binary(RankExpression left, string op, RankExpression right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        return new RankExpression($"({left.AsOperand()} {op} {right.AsOperand()})", Form.Computed);
    }

    private static RankExpression ComposeCall(string name, RankExpression[] arguments, Form form) =>
        new($"{name}({string.Join(", ", arguments.Select(argument => argument.AsOperand()))})", form);

    private string AsOperand() => _form == Form.Raw ? $"({_text})" : _text;

    internal static void RequireFeatures(RankExpression[] features)
    {
        ArgumentNullException.ThrowIfNull(features);
        foreach (var feature in features)
        {
            if (feature is null)
                throw new ArgumentException("Rank features cannot be null.", nameof(features));
            feature.RequireFeature(nameof(features));
        }
    }

    private void RequireFeature(string paramName)
    {
        if (_form == Form.Computed)
            throw new ArgumentException("Use a rank feature or define a named function for the expression.", paramName);
    }

    internal static string ValidateIdentifier(string name, string paramName)
    {
        if (!IdentifierSyntax.IsSimple(name))
            throw new ArgumentException($"'{name}' is not a valid ranking identifier.", paramName);

        return name;
    }

    private static string ValidatePath(string name, string paramName)
    {
        if (string.IsNullOrEmpty(name) || !name.Split('.').All(segment => IdentifierSyntax.IsSimple(segment)))
            throw new ArgumentException($"'{name}' is not a valid ranking field or input name.", paramName);

        return name;
    }
}
