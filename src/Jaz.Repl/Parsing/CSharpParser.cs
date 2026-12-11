using System.Text;
using Jaz.Repl.Ast;
using Jaz.Repl.Lexing;

namespace Jaz.Repl.Parsing;

internal sealed class CSharpParser
{
    private static readonly HashSet<string> AllowedTypes =
    [
        "var",
        "void",
        "object",
        "string",
        "char",
        "bool",
        "byte",
        "sbyte",
        "short",
        "ushort",
        "int",
        "uint",
        "long",
        "ulong",
        "float",
        "double",
        "decimal",
        "List",
        "Dictionary",
        "IEnumerable",
        "IReadOnlyList",
        "IReadOnlyDictionary",
        "JsonNode",
        "JsonObject",
        "JsonArray",
        "JsonValue",
        "Regex",
        "StringBuilder",
        "DateTime",
        "DateTimeOffset",
        "TimeSpan",
        "Guid",
        "Index",
        "Range",
        "Exception",
        "ArgumentException",
        "ArgumentNullException",
        "InvalidOperationException",
        "NotSupportedException",
        "FormatException",
        "OverflowException",
        "DivideByZeroException",
        "NullReferenceException",
        "IndexOutOfRangeException",
        "KeyNotFoundException",
        "IOException",
        "TimeoutException",
        "CancellationException"
    ];

    private static readonly HashSet<string> DisallowedKeywords =
    [
        "using",
        "namespace",
        "unsafe",
        "dynamic",
        "class",
        "struct",
        "interface",
        "record",
        "enum",
        "delegate",
        "assembly",
        "module",
        "fixed",
        "stackalloc",
        "sizeof",
        "unchecked",
        "checked"
    ];

    private static readonly HashSet<string> DisallowedMembers =
    [
        "GetType",
        "GetMethod",
        "GetMethods",
        "GetProperty",
        "GetProperties",
        "GetField",
        "GetFields",
        "GetMembers",
        "GetExecutingAssembly",
        "CreateDelegate",
        "MakeGenericType",
        "DynamicInvoke"
    ];

    private readonly IReadOnlyList<Token> _tokens;
    private int _index;
    private int _pendingCloseAngles;

    public CSharpParser(string source)
        : this(new CSharpLexer(source).Lex())
    {
    }

    private CSharpParser(IReadOnlyList<Token> tokens) => _tokens = tokens;

    public ReplProgram Parse()
    {
        List<ReplStatement> statements = [];
        SourceSpan start = Current.Span;
        while (Current.Kind != TokenKind.End)
        {
            statements.Add(ParseStatement());
        }

        SourceSpan end = Current.Span;
        return new ReplProgram(statements, start.ExtendTo(end));
    }

    private ReplStatement ParseStatement()
    {
        if (IsWordIn(DisallowedKeywords))
        {
            throw Syntax($"The syntax '{Current.Text}' is not allowed.");
        }

        if (Match(";"))
        {
            return new EmptyStatement(Previous.Span);
        }

        if (Match("{"))
        {
            return ParseBlockAfterOpen(Previous.Span);
        }

        if (MatchWord("if"))
        {
            return ParseIf(Previous.Span);
        }

        if (MatchWord("while"))
        {
            return ParseWhile(Previous.Span);
        }

        if (MatchWord("do"))
        {
            return ParseDoWhile(Previous.Span);
        }

        if (MatchWord("for"))
        {
            return ParseFor(Previous.Span);
        }

        if (MatchWord("foreach"))
        {
            return ParseForEach(Previous.Span);
        }

        if (MatchWord("switch"))
        {
            return ParseSwitchStatement(Previous.Span);
        }

        if (MatchWord("try"))
        {
            return ParseTry(Previous.Span);
        }

        if (MatchWord("break"))
        {
            SourceSpan span = Previous.Span;
            Expect(";");
            return new BreakStatement(span);
        }

        if (MatchWord("continue"))
        {
            SourceSpan span = Previous.Span;
            Expect(";");
            return new ContinueStatement(span);
        }

        if (MatchWord("return"))
        {
            SourceSpan span = Previous.Span;
            if (Match(";"))
            {
                return new ReturnStatement(null, span);
            }

            ReplExpression returnExpression = ParseExpression();
            Expect(";");
            return new ReturnStatement(returnExpression, span);
        }

        if (MatchWord("throw"))
        {
            SourceSpan span = Previous.Span;
            if (Match(";"))
            {
                return new ThrowStatement(null, span);
            }

            ReplExpression throwExpression = ParseExpression();
            Expect(";");
            return new ThrowStatement(throwExpression, span);
        }

        RejectPointerType();

        if (LooksLikeLocalFunction())
        {
            return ParseLocalFunction();
        }

        if (LooksLikeDeclaration())
        {
            return ParseDeclarationStatement(requireSemicolon: true);
        }

        ReplExpression expression = ParseExpression();
        if (!Match(";") && Current.Kind != TokenKind.End)
        {
            Expect(";");
        }

        return new ExpressionStatement(expression, expression.Span);
    }

    private BlockStatement ParseBlockAfterOpen(SourceSpan open)
    {
        List<ReplStatement> statements = [];
        while (!Check("}") && Current.Kind != TokenKind.End)
        {
            statements.Add(ParseStatement());
        }

        SourceSpan close = Expect("}").Span;
        return new BlockStatement(statements, open.ExtendTo(close));
    }

    private IfStatement ParseIf(SourceSpan start)
    {
        Expect("(");
        ReplExpression condition = ParseExpression();
        Expect(")");
        ReplStatement then = ParseStatement();
        ReplStatement? @else = MatchWord("else") ? ParseStatement() : null;
        return new IfStatement(condition, then, @else, start.ExtendTo(@else?.Span ?? then.Span));
    }

    private WhileStatement ParseWhile(SourceSpan start)
    {
        Expect("(");
        ReplExpression condition = ParseExpression();
        Expect(")");
        ReplStatement body = ParseStatement();
        return new WhileStatement(condition, body, start.ExtendTo(body.Span));
    }

    private DoWhileStatement ParseDoWhile(SourceSpan start)
    {
        ReplStatement body = ParseStatement();
        ExpectWord("while");
        Expect("(");
        ReplExpression condition = ParseExpression();
        Expect(")");
        SourceSpan end = Expect(";").Span;
        return new DoWhileStatement(condition, body, start.ExtendTo(end));
    }

    private ForStatement ParseFor(SourceSpan start)
    {
        Expect("(");
        ReplStatement? initializer = null;
        if (!Check(";"))
        {
            if (LooksLikeDeclaration())
            {
                initializer = ParseDeclarationStatement(requireSemicolon: false);
            }
            else
            {
                initializer = new ExpressionStatement(ParseExpression(), PreviousOrCurrentSpan());
            }
        }

        Expect(";");
        ReplExpression? condition = Check(";") ? null : ParseExpression();
        Expect(";");
        List<ReplExpression> iterators = [];
        if (!Check(")"))
        {
            do
            {
                iterators.Add(ParseExpression());
            }
            while (Match(","));
        }

        Expect(")");
        ReplStatement body = ParseStatement();
        return new ForStatement(initializer, condition, iterators, body, start.ExtendTo(body.Span));
    }

    private ForEachStatement ParseForEach(SourceSpan start)
    {
        Expect("(");
        ReplTypeSyntax type = ParseType(allowVar: true);
        string name = ExpectIdentifier("Expected a foreach variable name.").Text;
        ExpectWord("in");
        ReplExpression collection = ParseExpression();
        Expect(")");
        ReplStatement body = ParseStatement();
        return new ForEachStatement(type, name, collection, body, start.ExtendTo(body.Span));
    }

    private SwitchStatement ParseSwitchStatement(SourceSpan start)
    {
        Expect("(");
        ReplExpression expression = ParseExpression();
        Expect(")");
        Expect("{");
        List<SwitchSection> sections = [];
        while (!Check("}") && Current.Kind != TokenKind.End)
        {
            SourceSpan sectionStart = Current.Span;
            List<ReplPattern> labels = [];
            bool sawDefault = false;
            while (CheckWord("case") || CheckWord("default"))
            {
                if (MatchWord("default"))
                {
                    sawDefault = true;
                    labels.Add(new DiscardPattern(Previous.Span));
                }
                else
                {
                    ExpectWord("case");
                    labels.Add(ParsePattern());
                }

                Expect(":");
            }

            if (labels.Count == 0)
            {
                throw Syntax("Expected 'case' or 'default'.");
            }

            if (sawDefault && labels.Count != 1)
            {
                throw Syntax("The default label cannot be combined with other labels.");
            }

            List<ReplStatement> statements = [];
            while (!CheckWord("case") &&
                   !CheckWord("default") &&
                   !Check("}") &&
                   Current.Kind != TokenKind.End)
            {
                statements.Add(ParseStatement());
            }

            sections.Add(new SwitchSection(labels, statements, sectionStart.ExtendTo(
                statements.Count > 0 ? statements[^1].Span : Previous.Span)));
        }

        SourceSpan end = Expect("}").Span;
        return new SwitchStatement(expression, sections, start.ExtendTo(end));
    }

    private TryStatement ParseTry(SourceSpan start)
    {
        Expect("{");
        BlockStatement tryBlock = ParseBlockAfterOpen(Previous.Span);
        List<CatchClause> catches = [];
        while (MatchWord("catch"))
        {
            SourceSpan catchStart = Previous.Span;
            ReplTypeSyntax? type = null;
            string? name = null;
            if (Match("("))
            {
                type = ParseType(allowVar: false);
                if (!Check(")"))
                {
                    name = ExpectIdentifier("Expected a catch variable name.").Text;
                }

                Expect(")");
            }

            Expect("{");
            BlockStatement body = ParseBlockAfterOpen(Previous.Span);
            catches.Add(new CatchClause(type, name, body, catchStart.ExtendTo(body.Span)));
        }

        BlockStatement? finallyBlock = null;
        if (MatchWord("finally"))
        {
            Expect("{");
            finallyBlock = ParseBlockAfterOpen(Previous.Span);
        }

        if (catches.Count == 0 && finallyBlock is null)
        {
            throw Syntax("A try statement requires a catch or finally block.");
        }

        return new TryStatement(
            tryBlock,
            catches,
            finallyBlock,
            start.ExtendTo(finallyBlock?.Span ?? catches[^1].Span));
    }

    private LocalFunctionStatement ParseLocalFunction()
    {
        SourceSpan start = Current.Span;
        bool isAsync = MatchWord("async");
        ReplTypeSyntax returnType = ParseType(allowVar: false);
        string name = ExpectIdentifier("Expected a local function name.").Text;
        IReadOnlyList<ParameterSyntax> parameters = ParseTypedParameters();
        BlockStatement? blockBody = null;
        ReplExpression? expressionBody = null;
        SourceSpan end;
        if (Match("=>"))
        {
            expressionBody = ParseExpression();
            end = Expect(";").Span;
        }
        else
        {
            Expect("{");
            blockBody = ParseBlockAfterOpen(Previous.Span);
            end = blockBody.Span;
        }

        return new LocalFunctionStatement(
            returnType,
            name,
            parameters,
            blockBody,
            expressionBody,
            isAsync,
            start.ExtendTo(end));
    }

    private DeclarationStatement ParseDeclarationStatement(bool requireSemicolon)
    {
        SourceSpan start = Current.Span;
        ReplTypeSyntax type = ParseType(allowVar: true);
        List<VariableDeclarator> declarators = [];
        do
        {
            Token identifier = ExpectIdentifier("Expected a variable name.");
            ReplExpression? initializer = Match("=") ? ParseExpression() : null;
            if (type.Name == "var" && initializer is null)
            {
                throw Syntax("A var declaration requires an initializer.", identifier);
            }

            declarators.Add(new VariableDeclarator(
                identifier.Text,
                initializer,
                identifier.Span.ExtendTo(initializer?.Span ?? identifier.Span)));
        }
        while (Match(","));

        SourceSpan end = requireSemicolon ? Expect(";").Span : Current.Span;
        return new DeclarationStatement(type, declarators, start.ExtendTo(end));
    }

    private ReplExpression ParseExpression() => ParseAssignment();

    private ReplExpression ParseAssignment()
    {
        ReplExpression left = ParseConditional();
        if (IsAssignmentOperator(Current))
        {
            string op = Current.Text;
            SourceSpan operatorSpan = Current.Span;
            Advance();
            ReplExpression right = ParseAssignment();
            return new AssignmentExpression(op, left, right, left.Span.ExtendTo(right.Span));
        }

        return left;
    }

    private ReplExpression ParseConditional()
    {
        ReplExpression condition = ParseNullCoalescing();
        if (!Match("?"))
        {
            return condition;
        }

        ReplExpression whenTrue = ParseExpression();
        Expect(":");
        ReplExpression whenFalse = ParseExpression();
        return new ConditionalExpression(
            condition,
            whenTrue,
            whenFalse,
            condition.Span.ExtendTo(whenFalse.Span));
    }

    private ReplExpression ParseNullCoalescing()
    {
        ReplExpression left = ParseLogicalOr();
        if (Match("??"))
        {
            ReplExpression right = ParseNullCoalescing();
            return new BinaryExpression("??", left, right, left.Span.ExtendTo(right.Span));
        }

        return left;
    }

    private ReplExpression ParseLogicalOr() =>
        ParseLeftAssociative(ParseLogicalAnd, "||");

    private ReplExpression ParseLogicalAnd() =>
        ParseLeftAssociative(ParseBitwiseOr, "&&");

    private ReplExpression ParseBitwiseOr() =>
        ParseLeftAssociative(ParseBitwiseXor, "|");

    private ReplExpression ParseBitwiseXor() =>
        ParseLeftAssociative(ParseBitwiseAnd, "^");

    private ReplExpression ParseBitwiseAnd() =>
        ParseLeftAssociative(ParseEquality, "&");

    private ReplExpression ParseEquality() =>
        ParseLeftAssociative(ParseRelational, "==", "!=");

    private ReplExpression ParseRelational()
    {
        ReplExpression left = ParseShift();
        while (true)
        {
            if (Check("<") || Check(">") || Check("<=") || Check(">="))
            {
                string op = Advance().Text;
                ReplExpression right = ParseShift();
                left = new BinaryExpression(op, left, right, left.Span.ExtendTo(right.Span));
                continue;
            }

            if (MatchWord("is"))
            {
                bool negated = MatchWord("not");
                ReplPattern pattern = ParsePattern();
                left = new IsExpression(left, negated, pattern, left.Span.ExtendTo(pattern.Span));
                continue;
            }

            if (MatchWord("as"))
            {
                ReplTypeSyntax type = ParseType(allowVar: false);
                left = new AsExpression(left, type, left.Span.ExtendTo(type.Span));
                continue;
            }

            return left;
        }
    }

    private ReplExpression ParseShift() =>
        ParseLeftAssociative(ParseRange, "<<", ">>", ">>>");

    private ReplExpression ParseRange()
    {
        if (Match(".."))
        {
            SourceSpan start = Previous.Span;
            ReplExpression? end = CanStartExpression(Current) ? ParseAdditive() : null;
            return new RangeExpression(null, end, start.ExtendTo(end?.Span ?? start));
        }

        ReplExpression left = ParseAdditive();
        if (Match(".."))
        {
            SourceSpan dot = Previous.Span;
            ReplExpression? end = CanStartExpression(Current) ? ParseAdditive() : null;
            return new RangeExpression(left, end, left.Span.ExtendTo(end?.Span ?? dot));
        }

        return left;
    }

    private ReplExpression ParseAdditive() =>
        ParseLeftAssociative(ParseMultiplicative, "+", "-");

    private ReplExpression ParseMultiplicative() =>
        ParseLeftAssociative(ParseUnary, "*", "/", "%");

    private ReplExpression ParseUnary()
    {
        if (MatchWord("await"))
        {
            SourceSpan start = Previous.Span;
            ReplExpression operand = ParseUnary();
            return new AwaitExpression(operand, start.ExtendTo(operand.Span));
        }

        if (Check("+") || Check("-") || Check("!") || Check("~") || Check("^"))
        {
            string op = Advance().Text;
            SourceSpan start = Previous.Span;
            ReplExpression operand = ParseUnary();
            return new UnaryExpression(op, operand, start.ExtendTo(operand.Span));
        }

        if (Match("++") || Match("--"))
        {
            string op = Previous.Text;
            SourceSpan start = Previous.Span;
            return new IncrementExpression(op, ParseUnary(), IsPrefix: true, start.ExtendTo(Previous.Span));
        }

        if (CheckWord("async"))
        {
            SourceSpan start = Current.Span;
            Advance();
            return ParseLambda(start, isAsync: true);
        }

        if (Check("(") && LooksLikeLambdaParameters())
        {
            SourceSpan start = Current.Span;
            return ParseLambda(start, isAsync: false);
        }

        if (Current.Kind == TokenKind.Identifier &&
            IsSyntax(Peek(1), "=>") &&
            !IsWord(Current, "true") &&
            !IsWord(Current, "false") &&
            !IsWord(Current, "null"))
        {
            return ParseLambda(Current.Span, isAsync: false);
        }

        if (Check("(") && LooksLikeCast())
        {
            SourceSpan start = Advance().Span;
            ReplTypeSyntax type = ParseType(allowVar: false);
            Expect(")");
            ReplExpression operand = ParseUnary();
            return new CastExpression(type, operand, start.ExtendTo(operand.Span));
        }

        return ParsePrimaryAndPostfix();
    }

    private ReplExpression ParsePrimaryAndPostfix()
    {
        ReplExpression expression = ParsePrimary();
        while (true)
        {
            if (Match("."))
            {
                SourceSpan start = Previous.Span;
                string name = ExpectIdentifier("Expected a member name.").Text;
                RejectMember(expression, name, Previous.Span);
                IReadOnlyList<ReplTypeSyntax> typeArguments = ParseGenericArgumentsIfPresent();
                expression = new MemberExpression(
                    expression,
                    name,
                    IsConditional: IsNullPropagating(expression),
                    typeArguments,
                    expression.Span.ExtendTo(Previous.Span));
                continue;
            }

            if (Match("?."))
            {
                string name = ExpectIdentifier("Expected a member name.").Text;
                RejectMember(expression, name, Previous.Span);
                IReadOnlyList<ReplTypeSyntax> typeArguments = ParseGenericArgumentsIfPresent();
                expression = new MemberExpression(
                    expression,
                    name,
                    IsConditional: true,
                    typeArguments,
                    expression.Span.ExtendTo(Previous.Span));
                continue;
            }

            if (Check("?") && IsSyntax(Peek(1), "["))
            {
                SourceSpan start = Advance().Span;
                Advance();
                List<ReplExpression> arguments = [ParseExpression()];
                while (Match(","))
                {
                    arguments.Add(ParseExpression());
                }

                SourceSpan end = Expect("]").Span;
                expression = new IndexExpression(
                    expression,
                    arguments,
                    IsConditional: true,
                    expression.Span.ExtendTo(end));
                continue;
            }

            if (Match("["))
            {
                List<ReplExpression> arguments = [ParseExpression()];
                while (Match(","))
                {
                    arguments.Add(ParseExpression());
                }

                SourceSpan end = Expect("]").Span;
                expression = new IndexExpression(
                    expression,
                    arguments,
                    IsConditional: IsNullPropagating(expression),
                    expression.Span.ExtendTo(end));
                continue;
            }

            if (Match("("))
            {
                expression = new InvocationExpression(
                    expression,
                    ParseArguments(),
                    expression.Span.ExtendTo(Previous.Span));
                continue;
            }

            if (Match("++") || Match("--"))
            {
                expression = new IncrementExpression(
                    Previous.Text,
                    expression,
                    IsPrefix: false,
                    expression.Span.ExtendTo(Previous.Span));
                continue;
            }

            if (MatchWord("switch"))
            {
                expression = ParseSwitchExpression(expression);
                continue;
            }

            return expression;
        }
    }

    private ReplExpression ParsePrimary()
    {
        Token token = Current;
        if (MatchWord("null"))
        {
            return new LiteralExpression(null, LiteralKind.Null, token.Span);
        }

        if (MatchWord("true") || MatchWord("false"))
        {
            return new LiteralExpression(
                IsWord(token, "true"),
                LiteralKind.Boolean,
                token.Span);
        }

        if (MatchWord("new"))
        {
            return ParseNew(token.Span);
        }

        if (MatchWord("typeof"))
        {
            Expect("(");
            ReplTypeSyntax type = ParseType(allowVar: false);
            SourceSpan end = Expect(")").Span;
            return new TypeOfExpression(type, token.Span.ExtendTo(end));
        }

        if (MatchWord("nameof"))
        {
            Expect("(");
            ReplExpression target = ParseExpression();
            SourceSpan end = Expect(")").Span;
            return new NameOfExpression(target, token.Span.ExtendTo(end));
        }

        if (Match("["))
        {
            List<ReplExpression> items = [];
            if (!Check("]"))
            {
                do
                {
                    items.Add(ParseExpression());
                }
                while (Match(",") && !Check("]"));
            }

            SourceSpan end = Expect("]").Span;
            return new CollectionExpression(items, token.Span.ExtendTo(end));
        }

        if (Match("("))
        {
            ReplExpression first = ParseExpression();
            if (!Match(","))
            {
                SourceSpan end = Expect(")").Span;
                return first;
            }

            List<ReplExpression> items = [first];
            do
            {
                if (Check(")"))
                {
                    break;
                }

                items.Add(ParseExpression());
            }
            while (Match(","));

            SourceSpan endTuple = Expect(")").Span;
            return new TupleExpression(items, token.Span.ExtendTo(endTuple));
        }

        if (Current.Kind is TokenKind.Integer or TokenKind.LongInteger or TokenKind.Double or TokenKind.Decimal)
        {
            Advance();
            LiteralKind kind = CurrentOrPreviousKind(token);
            return new LiteralExpression(token.Value, kind, token.Span);
        }

        if (Current.Kind is TokenKind.Character)
        {
            Advance();
            return new LiteralExpression(token.Value, LiteralKind.Character, token.Span);
        }

        if (Current.Kind is TokenKind.String or TokenKind.VerbatimString or TokenKind.RawString)
        {
            Advance();
            return new LiteralExpression(token.Value, LiteralKind.String, token.Span);
        }

        if (Current.Kind == TokenKind.InterpolatedString)
        {
            Advance();
            return ParseInterpolatedString((string)(token.Value ?? string.Empty), token.Span);
        }

        if (Current.Kind == TokenKind.Identifier)
        {
            Advance();
            return new IdentifierExpression(token.Text, token.Span);
        }

        throw Syntax("Expected an expression.");
    }

    private ReplExpression ParseNew(SourceSpan newSpan)
    {
        if (Match("["))
        {
            Expect("]");
            Expect("{");
            IReadOnlyList<ReplExpression> initializer = ParseArrayInitializer();
            return new ArrayCreationExpression(null, [], initializer, newSpan.ExtendTo(Previous.Span));
        }

        ReplTypeSyntax type = ParseTypeWithoutArray(allowVar: false);
        if (Match("["))
        {
            List<ReplExpression> lengths = [];
            if (!Check("]"))
            {
                lengths.Add(ParseExpression());
            }

            Expect("]");
            List<ReplExpression> initializer = [];
            if (Match("{"))
            {
                initializer.AddRange(ParseArrayInitializer());
            }

            return new ArrayCreationExpression(
                type,
                lengths,
                initializer,
                newSpan.ExtendTo(Previous.Span));
        }

        List<CallArgument> arguments = [];
        if (Match("("))
        {
            arguments.AddRange(ParseArguments());
        }

        List<InitializerItem> initializerItems = [];
        if (Match("{"))
        {
            initializerItems.AddRange(ParseInitializerItems());
        }

        return new NewExpression(
            type,
            arguments,
            initializerItems,
            newSpan.ExtendTo(Previous.Span));
    }

    private IReadOnlyList<ReplExpression> ParseArrayInitializer()
    {
        List<ReplExpression> values = [];
        if (!Check("}"))
        {
            do
            {
                values.Add(ParseExpression());
            }
            while (Match(",") && !Check("}"));
        }

        Expect("}");
        return values;
    }

    private IReadOnlyList<InitializerItem> ParseInitializerItems()
    {
        List<InitializerItem> items = [];
        while (!Check("}") && Current.Kind != TokenKind.End)
        {
            SourceSpan start = Current.Span;
            if (Check("[") && LooksLikeIndexInitializer())
            {
                Advance();
                ReplExpression key = ParseExpression();
                Expect("]");
                Expect("=");
                ReplExpression value = ParseExpression();
                items.Add(new InitializerItem(key, value, InitializerKind.IndexAssignment, start.ExtendTo(value.Span)));
            }
            else if (Match("{"))
            {
                ReplExpression key = ParseExpression();
                Expect(",");
                ReplExpression value = ParseExpression();
                Expect("}");
                items.Add(new InitializerItem(key, value, InitializerKind.Pair, start.ExtendTo(value.Span)));
            }
            else
            {
                ReplExpression value = ParseExpression();
                items.Add(new InitializerItem(null, value, InitializerKind.Value, value.Span));
            }

            if (!Match(",") && !Check("}"))
            {
                throw Syntax("Expected ',' or '}' in the initializer.");
            }
        }

        Expect("}");
        return items;
    }

    private bool LooksLikeIndexInitializer()
    {
        int depth = 0;
        for (int index = _index; index < _tokens.Count; index++)
        {
            Token token = _tokens[index];
            if (IsSyntax(token, "["))
            {
                depth++;
            }
            else if (IsSyntax(token, "]"))
            {
                depth--;
                if (depth == 0)
                {
                    return index + 1 < _tokens.Count &&
                           IsSyntax(_tokens[index + 1], "=");
                }
            }
        }

        return false;
    }

    private IReadOnlyList<CallArgument> ParseArguments()
    {
        List<CallArgument> arguments = [];
        if (Check(")"))
        {
            Expect(")");
            return arguments;
        }

        do
        {
            SourceSpan start = Current.Span;
            string? name = null;
            if (Current.Kind == TokenKind.Identifier && IsSyntax(Peek(1), ":"))
            {
                name = Advance().Text;
                Advance();
            }

            if (MatchWord("out"))
            {
                if (MatchWord("var"))
                {
                    string variable = ExpectIdentifier("Expected an out variable name.").Text;
                    arguments.Add(new CallArgument(
                        null,
                        name,
                        ArgumentDirection.OutDeclaration,
                        variable,
                        start.ExtendTo(Previous.Span)));
                }
                else
                {
                    string variable = ExpectIdentifier("Expected an out variable name.").Text;
                    arguments.Add(new CallArgument(
                        null,
                        name,
                        ArgumentDirection.Out,
                        variable,
                        start.ExtendTo(Previous.Span)));
                }
            }
            else
            {
                ReplExpression value = ParseExpression();
                arguments.Add(new CallArgument(
                    value,
                    name,
                    ArgumentDirection.Value,
                    null,
                    start.ExtendTo(value.Span)));
            }
        }
        while (Match(",") && !Check(")"));

        Expect(")");
        return arguments;
    }

    private SwitchExpression ParseSwitchExpression(ReplExpression operand)
    {
        Expect("{");
        List<SwitchArm> arms = [];
        while (!Check("}") && Current.Kind != TokenKind.End)
        {
            SourceSpan start = Current.Span;
            ReplPattern pattern = ParsePattern();
            ReplExpression? guard = null;
            if (MatchWord("when"))
            {
                guard = ParseExpression();
            }

            Expect("=>");
            ReplExpression result = ParseExpression();
            arms.Add(new SwitchArm(pattern, guard, result, start.ExtendTo(result.Span)));
            if (!Match(",") && !Check("}"))
            {
                throw Syntax("Expected ',' or '}' in the switch expression.");
            }
        }

        SourceSpan end = Expect("}").Span;
        return new SwitchExpression(operand, arms, operand.Span.ExtendTo(end));
    }

    private ReplPattern ParsePattern()
    {
        SourceSpan start = Current.Span;
        if (MatchWord("_"))
        {
            return new DiscardPattern(start);
        }

        if (CheckWord("null"))
        {
            ReplExpression expression = ParsePrimary();
            return new ConstantPattern(expression, expression.Span);
        }

        int saved = _index;
        if (LooksLikeTypeAtCurrent())
        {
            ReplTypeSyntax type = ParseType(allowVar: false);
            string? name = null;
            if (Current.Kind == TokenKind.Identifier &&
                !CheckWord("when") &&
                !Check(":"))
            {
                name = Advance().Text;
            }

            return new TypePattern(type, name, start.ExtendTo(Previous.Span));
        }

        _index = saved;
        ReplExpression constant = ParseExpression();
        return new ConstantPattern(constant, start.ExtendTo(constant.Span));
    }

    private InterpolatedStringExpression ParseInterpolatedString(string text, SourceSpan span)
    {
        List<InterpolationPart> parts = [];
        StringBuilder buffer = new();
        for (int index = 0; index < text.Length;)
        {
            if (text[index] == '{')
            {
                if (index + 1 < text.Length && text[index + 1] == '{')
                {
                    buffer.Append('{');
                    index += 2;
                    continue;
                }

                if (buffer.Length > 0)
                {
                    parts.Add(new InterpolationPart(buffer.ToString(), null, null));
                    buffer.Clear();
                }

                int close = FindInterpolationClose(text, index + 1);
                if (close < 0)
                {
                    throw Syntax("The interpolation expression is not closed.");
                }

                string contents = text[(index + 1)..close];
                SplitInterpolation(contents, out string expression, out string? format);
                CSharpParser nested = new(expression);
                ReplExpression parsed = nested.ParseExpressionOnly();
                parts.Add(new InterpolationPart(null, parsed, format));
                index = close + 1;
                continue;
            }

            if (text[index] == '}' && index + 1 < text.Length && text[index + 1] == '}')
            {
                buffer.Append('}');
                index += 2;
                continue;
            }

            if (text[index] == '}')
            {
                throw Syntax("The interpolation brace is not balanced.");
            }

            buffer.Append(text[index++]);
        }

        if (buffer.Length > 0)
        {
            parts.Add(new InterpolationPart(buffer.ToString(), null, null));
        }

        return new InterpolatedStringExpression(parts, span);
    }

    private ReplExpression ParseExpressionOnly()
    {
        ReplExpression expression = ParseExpression();
        if (Current.Kind != TokenKind.End)
        {
            throw Syntax("Unexpected syntax after the interpolation expression.");
        }

        return expression;
    }

    private static int FindInterpolationClose(string text, int start)
    {
        int depth = 0;
        bool inString = false;
        for (int index = start; index < text.Length; index++)
        {
            char current = text[index];
            if (current == '"' && (index == 0 || text[index - 1] != '\\'))
            {
                inString = !inString;
                continue;
            }

            if (inString)
            {
                continue;
            }

            if (current is '(' or '[' or '{')
            {
                depth++;
            }
            else if (current is ')' or ']')
            {
                depth--;
            }
            else if (current == '}' && depth == 0)
            {
                return index;
            }
            else if (current == '}')
            {
                depth--;
            }
        }

        return -1;
    }

    private static void SplitInterpolation(string contents, out string expression, out string? format)
    {
        int depth = 0;
        bool inString = false;
        for (int index = 0; index < contents.Length; index++)
        {
            char current = contents[index];
            if (current == '"' && (index == 0 || contents[index - 1] != '\\'))
            {
                inString = !inString;
                continue;
            }

            if (inString)
            {
                continue;
            }

            if (current is '(' or '[' or '{')
            {
                depth++;
            }
            else if (current is ')' or ']' or '}')
            {
                depth--;
            }
            else if (current == ':' && depth == 0)
            {
                expression = contents[..index].Trim();
                format = contents[(index + 1)..].Trim();
                return;
            }
        }

        expression = contents.Trim();
        format = null;
    }

    private ReplExpression ParseLambda(SourceSpan start, bool isAsync)
    {
        IReadOnlyList<ParameterSyntax> parameters;
        if (Match("("))
        {
            parameters = ParseLambdaParameterList();
        }
        else
        {
            string name = ExpectIdentifier("Expected a lambda parameter.").Text;
            parameters = [new ParameterSyntax(null, name)];
        }

        Expect("=>");
        if (Match("{"))
        {
            BlockStatement body = ParseBlockAfterOpen(Previous.Span);
            return new LambdaExpression(parameters, body, null, isAsync, start.ExtendTo(body.Span));
        }

        ReplExpression bodyExpression = ParseExpression();
        return new LambdaExpression(
            parameters,
            null,
            bodyExpression,
            isAsync,
            start.ExtendTo(bodyExpression.Span));
    }

    private IReadOnlyList<ParameterSyntax> ParseTypedParameters()
    {
        Expect("(");
        return ParseLambdaParameterList(requireTypes: true);
    }

    private IReadOnlyList<ParameterSyntax> ParseLambdaParameterList(bool requireTypes = false)
    {
        List<ParameterSyntax> parameters = [];
        if (!Check(")"))
        {
            do
            {
                int saved = _index;
                ReplTypeSyntax? type = null;
                if (LooksLikeTypeAtCurrent())
                {
                    int afterType = _index;
                    ReplTypeSyntax candidate = ParseType(allowVar: true);
                    if (Current.Kind == TokenKind.Identifier &&
                        !CheckWord("in") &&
                        !CheckWord("out"))
                    {
                        type = candidate;
                    }
                    else
                    {
                        _index = afterType;
                    }
                }

                if (requireTypes && type is null)
                {
                    _index = saved;
                    throw Syntax("Local function parameters require types.");
                }

                string name = ExpectIdentifier("Expected a parameter name.").Text;
                parameters.Add(new ParameterSyntax(type, name));
            }
            while (Match(","));
        }

        Expect(")");
        return parameters;
    }

    private ReplTypeSyntax ParseType(bool allowVar)
    {
        ReplTypeSyntax type = ParseTypeWithoutArray(allowVar);
        int rank = 0;
        while (Match("["))
        {
            Expect("]");
            rank++;
        }

        bool nullable = Match("?");
        return rank == 0 && !nullable
            ? type
            : new ReplTypeSyntax(type.Name, type.TypeArguments, rank, nullable, type.Span.ExtendTo(Previous.Span));
    }

    private ReplTypeSyntax ParseTypeWithoutArray(bool allowVar)
    {
        Token token = ExpectIdentifier("Expected a type name.");
        if (!IsAllowedType(token, allowVar))
        {
            throw Syntax($"The type '{token.Text}' is not allowed.", token);
        }

        List<ReplTypeSyntax> arguments = [];
        if (Match("<"))
        {
            do
            {
                arguments.Add(ParseType(allowVar: false));
            }
            while (Match(","));
            ExpectTypeClose();
        }

        if (IsWord(token, "List") && arguments.Count != 1)
        {
            throw Syntax("List requires one type argument.", token);
        }

        if (IsWord(token, "Dictionary") && arguments.Count != 2)
        {
            throw Syntax("Dictionary requires two type arguments.", token);
        }

        return new ReplTypeSyntax(
            token.Text,
            arguments,
            0,
            false,
            token.Span.ExtendTo(Previous.Span));
    }

    private IReadOnlyList<ReplTypeSyntax> ParseGenericArgumentsIfPresent()
    {
        if (!Check("<"))
        {
            return [];
        }

        int saved = _index;
        try
        {
            Advance();
            List<ReplTypeSyntax> types = [ParseType(allowVar: false)];
            while (Match(","))
            {
                types.Add(ParseType(allowVar: false));
            }

            ExpectTypeClose();
            if (!Check("("))
            {
                _index = saved;
                return [];
            }

            return types;
        }
        catch (CSharpSyntaxException)
        {
            _index = saved;
            return [];
        }
    }

    private ReplExpression ParseLeftAssociative(
        Func<ReplExpression> parseNext,
        params string[] operators)
    {
        ReplExpression left = parseNext();
        while (Current.Kind == TokenKind.Operator &&
               operators.Contains(Current.Text, StringComparer.Ordinal))
        {
            string op = Advance().Text;
            ReplExpression right = parseNext();
            left = new BinaryExpression(op, left, right, left.Span.ExtendTo(right.Span));
        }

        return left;
    }

    private Token ExpectTypeClose()
    {
        if (_pendingCloseAngles > 0)
        {
            _pendingCloseAngles--;
            return Previous;
        }

        if (Check(">"))
        {
            return Advance();
        }

        if (Check(">>") || Check(">>>"))
        {
            int count = Current.Text.Length;
            Token consumed = Advance();
            _pendingCloseAngles = count - 1;
            return consumed;
        }

        throw Syntax("Expected '>'.");
    }

    private void RejectPointerType()
    {
        int saved = _index;
        try
        {
            if (!IsAllowedType(Current, allowVar: false))
            {
                return;
            }

            ParseType(allowVar: false);
            if (Check("*"))
            {
                throw Syntax("Pointer types are not allowed.");
            }
        }
        catch (CSharpSyntaxException exception) when (!Check("*"))
        {
            if (exception.Message.Contains("Pointer", StringComparison.Ordinal))
            {
                throw;
            }
        }
        finally
        {
            _index = saved;
        }
    }

    private bool LooksLikeLocalFunction()
    {
        int saved = _index;
        try
        {
            MatchWord("async");
            if (!IsAllowedType(Current, allowVar: false))
            {
                return false;
            }

            ParseType(allowVar: false);
            if (Current.Kind != TokenKind.Identifier)
            {
                return false;
            }

            Advance();
            return Check("(");
        }
        catch (CSharpSyntaxException)
        {
            return false;
        }
        finally
        {
            _index = saved;
        }
    }

    private bool LooksLikeDeclaration()
    {
        int saved = _index;
        try
        {
            if (!IsAllowedType(Current, allowVar: true))
            {
                return false;
            }

            ParseType(allowVar: true);
            return Current.Kind == TokenKind.Identifier;
        }
        catch (CSharpSyntaxException)
        {
            return false;
        }
        finally
        {
            _index = saved;
        }
    }

    private bool LooksLikeTypeAtCurrent()
    {
        int saved = _index;
        try
        {
            ParseType(allowVar: false);
            return true;
        }
        catch (CSharpSyntaxException)
        {
            return false;
        }
        finally
        {
            _index = saved;
        }
    }

    private bool LooksLikeCast()
    {
        int saved = _index;
        try
        {
            Advance();
            ParseType(allowVar: false);
            if (!Match(")"))
            {
                return false;
            }

            return CanStartExpression(Current);
        }
        catch (CSharpSyntaxException)
        {
            return false;
        }
        finally
        {
            _index = saved;
        }
    }

    private bool LooksLikeLambdaParameters()
    {
        int saved = _index;
        try
        {
            Advance();
            if (Check(")"))
            {
                Advance();
                return Check("=>");
            }

            do
            {
                if (LooksLikeTypeAtCurrent())
                {
                    ParseType(allowVar: true);
                }

                if (Current.Kind != TokenKind.Identifier)
                {
                    return false;
                }

                Advance();
            }
            while (Match(","));

            return Match(")") && Check("=>");
        }
        finally
        {
            _index = saved;
        }
    }

    private static LiteralKind CurrentOrPreviousKind(Token token) =>
        token.Kind switch
        {
            TokenKind.Integer => LiteralKind.Integer,
            TokenKind.LongInteger => LiteralKind.Long,
            TokenKind.Decimal => LiteralKind.Decimal,
            _ => LiteralKind.Double
        };

    private static bool IsAssignmentOperator(Token token) =>
        token.Kind == TokenKind.Operator &&
        token.Text is "=" or "+=" or "-=" or "*=" or "/=" or "%=" or "??=";

    private static bool IsNullPropagating(ReplExpression expression) =>
        expression is MemberExpression { IsConditional: true } or
            IndexExpression { IsConditional: true } or
            InvocationExpression { Callee: MemberExpression { IsConditional: true } } or
            InvocationExpression { Callee: IndexExpression { IsConditional: true } };

    private static void RejectMember(
        ReplExpression receiver,
        string name,
        SourceSpan span)
    {
        bool dangerousFactory =
            (IsNamed(receiver, "Assembly") && name is "Load" or "LoadFrom" or "LoadFile") ||
            (IsNamed(receiver, "Activator") && name == "CreateInstance");
        if (DisallowedMembers.Contains(name) || dangerousFactory)
        {
            throw new CSharpSyntaxException(
                $"The member '{name}' is not allowed.",
                span.Position,
                span.Line,
                span.Column);
        }
    }

    private static bool IsNamed(ReplExpression expression, string name) =>
        expression is IdentifierExpression identifier
            ? identifier.Name == name
            : expression is MemberExpression member && member.Name == name;

    private static bool CanStartExpression(Token token) =>
        token.Kind is TokenKind.Identifier
            or TokenKind.Integer
            or TokenKind.LongInteger
            or TokenKind.Double
            or TokenKind.Decimal
            or TokenKind.Character
            or TokenKind.String
            or TokenKind.VerbatimString
            or TokenKind.InterpolatedString
            or TokenKind.RawString ||
        token.Kind is TokenKind.Operator or TokenKind.Punctuation &&
        token.Text is "(" or "[" or "+" or "-" or "!" or "~" or "^";

    private bool IsWordIn(HashSet<string> words) => Current.Kind == TokenKind.Identifier && words.Contains(Current.Text);

    private bool Check(string text) => IsSyntax(Current, text);

    private bool CheckWord(string text) => IsWord(Current, text);

    private bool Match(string text)
    {
        if (!Check(text))
        {
            return false;
        }

        Advance();
        return true;
    }

    private bool MatchWord(string text)
    {
        if (!CheckWord(text))
        {
            return false;
        }

        Advance();
        return true;
    }

    private Token Expect(string text)
    {
        if (text == ";" && Current.Kind == TokenKind.End)
        {
            return Previous;
        }

        if (!Match(text))
        {
            throw Syntax($"Expected '{text}'.");
        }

        return Previous;
    }

    private Token ExpectWord(string text)
    {
        if (!MatchWord(text))
        {
            throw Syntax($"Expected '{text}'.");
        }

        return Previous;
    }

    private static bool IsAllowedType(Token token, bool allowVar) =>
        token.Kind == TokenKind.Identifier &&
        ((AllowedTypes.Contains(token.Text) &&
          (allowVar || !IsWord(token, "var"))) ||
         IsWord(token, "Task") ||
         IsWord(token, "ValueTask"));

    private static bool IsSyntax(Token token, string text) =>
        token.Kind is TokenKind.Operator or TokenKind.Punctuation &&
        string.Equals(token.Text, text, StringComparison.Ordinal);

    private static bool IsWord(Token token, string text) =>
        token.Kind == TokenKind.Identifier &&
        string.Equals(token.Text, text, StringComparison.Ordinal);

    private Token ExpectIdentifier(string message)
    {
        if (Current.Kind != TokenKind.Identifier)
        {
            throw Syntax(message);
        }

        return Advance();
    }

    private Token Advance()
    {
        Token token = Current;
        if (_index < _tokens.Count - 1)
        {
            _index++;
        }

        return token;
    }

    private Token Current => _tokens[_index];

    private Token Previous => _tokens[Math.Max(0, _index - 1)];

    private Token Peek(int offset) => _tokens[Math.Min(_tokens.Count - 1, _index + offset)];

    private SourceSpan PreviousOrCurrentSpan() => _index > 0 ? Previous.Span : Current.Span;

    private CSharpSyntaxException Syntax(string message, Token? token = null)
    {
        SourceSpan span = (token ?? Current).Span;
        return new CSharpSyntaxException(message, span.Position, span.Line, span.Column);
    }
}
