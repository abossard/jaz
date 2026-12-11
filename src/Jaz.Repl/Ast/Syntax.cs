using Jaz.Repl.Lexing;

namespace Jaz.Repl.Ast;

internal sealed record ReplTypeSyntax(
    string Name,
    IReadOnlyList<ReplTypeSyntax> TypeArguments,
    int ArrayRank,
    bool IsNullable,
    SourceSpan Span);

internal sealed record ReplProgram(IReadOnlyList<ReplStatement> Statements, SourceSpan Span);

internal abstract record ReplStatement(SourceSpan Span);

internal sealed record EmptyStatement(SourceSpan Span) : ReplStatement(Span);

internal sealed record BlockStatement(IReadOnlyList<ReplStatement> Statements, SourceSpan Span)
    : ReplStatement(Span);

internal sealed record ExpressionStatement(ReplExpression Expression, SourceSpan Span)
    : ReplStatement(Span);

internal sealed record VariableDeclarator(
    string Name,
    ReplExpression? Initializer,
    SourceSpan Span);

internal sealed record DeclarationStatement(
    ReplTypeSyntax Type,
    IReadOnlyList<VariableDeclarator> Declarators,
    SourceSpan Span) : ReplStatement(Span);

internal sealed record IfStatement(
    ReplExpression Condition,
    ReplStatement Then,
    ReplStatement? Else,
    SourceSpan Span) : ReplStatement(Span);

internal sealed record WhileStatement(ReplExpression Condition, ReplStatement Body, SourceSpan Span)
    : ReplStatement(Span);

internal sealed record DoWhileStatement(ReplExpression Condition, ReplStatement Body, SourceSpan Span)
    : ReplStatement(Span);

internal sealed record ForStatement(
    ReplStatement? Initializer,
    ReplExpression? Condition,
    IReadOnlyList<ReplExpression> Iterators,
    ReplStatement Body,
    SourceSpan Span) : ReplStatement(Span);

internal sealed record ForEachStatement(
    ReplTypeSyntax Type,
    string Name,
    ReplExpression Collection,
    ReplStatement Body,
    SourceSpan Span) : ReplStatement(Span);

internal sealed record SwitchSection(
    IReadOnlyList<ReplPattern> Labels,
    IReadOnlyList<ReplStatement> Statements,
    SourceSpan Span);

internal sealed record SwitchStatement(
    ReplExpression Expression,
    IReadOnlyList<SwitchSection> Sections,
    SourceSpan Span) : ReplStatement(Span);

internal sealed record CatchClause(
    ReplTypeSyntax? Type,
    string? Name,
    BlockStatement Body,
    SourceSpan Span);

internal sealed record TryStatement(
    BlockStatement TryBlock,
    IReadOnlyList<CatchClause> Catches,
    BlockStatement? FinallyBlock,
    SourceSpan Span) : ReplStatement(Span);

internal sealed record BreakStatement(SourceSpan Span) : ReplStatement(Span);

internal sealed record ContinueStatement(SourceSpan Span) : ReplStatement(Span);

internal sealed record ReturnStatement(ReplExpression? Expression, SourceSpan Span) : ReplStatement(Span);

internal sealed record ThrowStatement(ReplExpression? Expression, SourceSpan Span) : ReplStatement(Span);

internal sealed record ParameterSyntax(ReplTypeSyntax? Type, string Name, bool IsAsyncTask = false);

internal sealed record LocalFunctionStatement(
    ReplTypeSyntax ReturnType,
    string Name,
    IReadOnlyList<ParameterSyntax> Parameters,
    BlockStatement? BlockBody,
    ReplExpression? ExpressionBody,
    bool IsAsync,
    SourceSpan Span) : ReplStatement(Span);

internal abstract record ReplExpression(SourceSpan Span);

internal enum LiteralKind
{
    Null,
    Boolean,
    Integer,
    Long,
    Double,
    Decimal,
    String,
    Character
}

internal sealed record LiteralExpression(object? Value, LiteralKind Kind, SourceSpan Span)
    : ReplExpression(Span);

internal sealed record IdentifierExpression(string Name, SourceSpan Span) : ReplExpression(Span);

internal sealed record InterpolationPart(string? Text, ReplExpression? Expression, string? Format);

internal sealed record InterpolatedStringExpression(
    IReadOnlyList<InterpolationPart> Parts,
    SourceSpan Span) : ReplExpression(Span);

internal sealed record UnaryExpression(string Operator, ReplExpression Operand, SourceSpan Span)
    : ReplExpression(Span);

internal sealed record BinaryExpression(
    string Operator,
    ReplExpression Left,
    ReplExpression Right,
    SourceSpan Span) : ReplExpression(Span);

internal sealed record ConditionalExpression(
    ReplExpression Condition,
    ReplExpression WhenTrue,
    ReplExpression WhenFalse,
    SourceSpan Span) : ReplExpression(Span);

internal sealed record AssignmentExpression(
    string Operator,
    ReplExpression Target,
    ReplExpression Value,
    SourceSpan Span) : ReplExpression(Span);

internal sealed record IncrementExpression(
    string Operator,
    ReplExpression Operand,
    bool IsPrefix,
    SourceSpan Span) : ReplExpression(Span);

internal sealed record MemberExpression(
    ReplExpression Receiver,
    string Name,
    bool IsConditional,
    IReadOnlyList<ReplTypeSyntax> TypeArguments,
    SourceSpan Span) : ReplExpression(Span);

internal sealed record IndexExpression(
    ReplExpression Receiver,
    IReadOnlyList<ReplExpression> Arguments,
    bool IsConditional,
    SourceSpan Span) : ReplExpression(Span);

internal enum ArgumentDirection
{
    Value,
    Out,
    OutDeclaration
}

internal sealed record CallArgument(
    ReplExpression? Value,
    string? Name,
    ArgumentDirection Direction,
    string? OutVariableName,
    SourceSpan Span);

internal sealed record InvocationExpression(
    ReplExpression Callee,
    IReadOnlyList<CallArgument> Arguments,
    SourceSpan Span) : ReplExpression(Span);

internal sealed record TypeOfExpression(ReplTypeSyntax Type, SourceSpan Span) : ReplExpression(Span);

internal sealed record NameOfExpression(ReplExpression Target, SourceSpan Span) : ReplExpression(Span);

internal sealed record CastExpression(ReplTypeSyntax Type, ReplExpression Operand, SourceSpan Span)
    : ReplExpression(Span);

internal sealed record IsExpression(
    ReplExpression Operand,
    bool IsNegated,
    ReplPattern Pattern,
    SourceSpan Span) : ReplExpression(Span);

internal sealed record AsExpression(
    ReplExpression Operand,
    ReplTypeSyntax Type,
    SourceSpan Span) : ReplExpression(Span);

internal sealed record TupleExpression(IReadOnlyList<ReplExpression> Items, SourceSpan Span)
    : ReplExpression(Span);

internal enum InitializerKind
{
    Value,
    Pair,
    IndexAssignment
}

internal sealed record InitializerItem(
    ReplExpression? Key,
    ReplExpression Value,
    InitializerKind Kind,
    SourceSpan Span);

internal sealed record NewExpression(
    ReplTypeSyntax Type,
    IReadOnlyList<CallArgument> Arguments,
    IReadOnlyList<InitializerItem> Initializer,
    SourceSpan Span) : ReplExpression(Span);

internal sealed record ArrayCreationExpression(
    ReplTypeSyntax? ElementType,
    IReadOnlyList<ReplExpression> Lengths,
    IReadOnlyList<ReplExpression> Initializer,
    SourceSpan Span) : ReplExpression(Span);

internal sealed record CollectionExpression(
    IReadOnlyList<ReplExpression> Items,
    SourceSpan Span) : ReplExpression(Span);

internal sealed record LambdaExpression(
    IReadOnlyList<ParameterSyntax> Parameters,
    BlockStatement? BlockBody,
    ReplExpression? ExpressionBody,
    bool IsAsync,
    SourceSpan Span) : ReplExpression(Span);

internal sealed record AwaitExpression(ReplExpression Operand, SourceSpan Span) : ReplExpression(Span);

internal sealed record RangeExpression(
    ReplExpression? Start,
    ReplExpression? End,
    SourceSpan Span) : ReplExpression(Span);

internal sealed record SwitchArm(
    ReplPattern Pattern,
    ReplExpression? Guard,
    ReplExpression Result,
    SourceSpan Span);

internal sealed record SwitchExpression(
    ReplExpression Operand,
    IReadOnlyList<SwitchArm> Arms,
    SourceSpan Span) : ReplExpression(Span);

internal abstract record ReplPattern(SourceSpan Span);

internal sealed record DiscardPattern(SourceSpan Span) : ReplPattern(Span);

internal sealed record ConstantPattern(ReplExpression Expression, SourceSpan Span) : ReplPattern(Span);

internal sealed record TypePattern(
    ReplTypeSyntax Type,
    string? VariableName,
    SourceSpan Span) : ReplPattern(Span);

internal sealed record DeclarationExpression(
    ReplTypeSyntax Type,
    string Name,
    SourceSpan Span) : ReplExpression(Span);
