using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Jaz.Repl.Ast;

namespace Jaz.Repl.Evaluation;

internal sealed class Evaluator
{
    private readonly CSharpReplState _state;
    private readonly RuntimeCatalog _catalog;
    private readonly ExecutionBudget _budget;
    private readonly HashSet<string> _declaredInCurrentSubmission = new(StringComparer.Ordinal);
    private int _functionDepth;
    private Exception? _currentException;

    public Evaluator(
        CSharpReplState state,
        ExecutionBudget budget)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _catalog = state.Catalog;
        _budget = budget ?? throw new ArgumentNullException(nameof(budget));
    }

    public async ValueTask<object?> EvaluateAsync(ReplProgram program)
    {
        object? last = null;
        foreach (ReplStatement statement in program.Statements)
        {
            last = await EvaluateStatementAsync(statement, _state.Root).ConfigureAwait(false);
        }

        return last;
    }

    private async ValueTask<object?> EvaluateStatementAsync(
        ReplStatement statement,
        EvaluationEnvironment environment)
    {
        _budget.Tick();
        switch (statement)
        {
            case EmptyStatement:
                return null;
            case BlockStatement block:
                return await EvaluateBlockAsync(
                        block,
                        new EvaluationEnvironment(environment))
                    .ConfigureAwait(false);
            case ExpressionStatement expression:
                object? value = await EvaluateExpressionAsync(expression.Expression, environment).ConfigureAwait(false);
                _state.Root.GetCell("_").Value = value;
                return value;
            case DeclarationStatement declaration:
                return await EvaluateDeclarationAsync(declaration, environment).ConfigureAwait(false);
            case IfStatement item:
                return ToBoolean(await EvaluateExpressionAsync(item.Condition, environment).ConfigureAwait(false))
                    ? await EvaluateStatementAsync(item.Then, environment).ConfigureAwait(false)
                    : item.Else is null
                        ? null
                        : await EvaluateStatementAsync(item.Else, environment).ConfigureAwait(false);
            case WhileStatement item:
                return await EvaluateWhileAsync(item, environment).ConfigureAwait(false);
            case DoWhileStatement item:
                return await EvaluateDoWhileAsync(item, environment).ConfigureAwait(false);
            case ForStatement item:
                return await EvaluateForAsync(item, environment).ConfigureAwait(false);
            case ForEachStatement item:
                return await EvaluateForEachAsync(item, environment).ConfigureAwait(false);
            case SwitchStatement item:
                return await EvaluateSwitchAsync(item, environment).ConfigureAwait(false);
            case TryStatement item:
                return await EvaluateTryAsync(item, environment).ConfigureAwait(false);
            case BreakStatement:
                throw BreakSignal.Instance;
            case ContinueStatement:
                throw ContinueSignal.Instance;
            case ReturnStatement item:
                throw new ReturnSignal(
                    item.Expression is null
                        ? null
                        : await EvaluateExpressionAsync(item.Expression, environment).ConfigureAwait(false));
            case ThrowStatement item:
                throw new RaiseSignal(
                    item.Expression is null
                        ? _currentException
                          ?? new InvalidOperationException("A bare throw is valid only inside a catch block.")
                        : await EvaluateExpressionAsync(item.Expression, environment).ConfigureAwait(false) as Exception
                          ?? throw new InvalidOperationException("A throw expression must produce an exception."));
            case LocalFunctionStatement item:
                BindLocalFunction(item, environment);
                return null;
            default:
                throw new InvalidOperationException("The statement is not supported.");
        }
    }

    private async ValueTask<object?> EvaluateBlockAsync(
        BlockStatement block,
        EvaluationEnvironment environment)
    {
        object? last = null;
        foreach (ReplStatement statement in block.Statements)
        {
            last = await EvaluateStatementAsync(statement, environment).ConfigureAwait(false);
        }

        return last;
    }

    private async ValueTask<object?> EvaluateDeclarationAsync(
        DeclarationStatement declaration,
        EvaluationEnvironment environment)
    {
        foreach (VariableDeclarator item in declaration.Declarators)
        {
            bool rootDeclaration = BeginDeclaration(environment, item.Name);
            object? value = item.Initializer is null
                ? DefaultValue(declaration.Type)
                : await EvaluateExpressionAsync(item.Initializer, environment).ConfigureAwait(false);
            CompleteDeclaration(
                environment,
                item.Name,
                _catalog.ConvertToType(value, declaration.Type),
                declaration.Type.Name == "var" ? null : declaration.Type,
                rootDeclaration);
        }

        return null;
    }

    private async ValueTask<object?> EvaluateWhileAsync(
        WhileStatement statement,
        EvaluationEnvironment environment)
    {
        object? last = null;
        while (ToBoolean(
                   await EvaluateExpressionAsync(statement.Condition, environment).ConfigureAwait(false)))
        {
            _budget.Tick();
            try
            {
                last = await EvaluateStatementAsync(statement.Body, environment).ConfigureAwait(false);
            }
            catch (ContinueSignal)
            {
                continue;
            }
            catch (BreakSignal)
            {
                break;
            }
        }

        return last;
    }

    private async ValueTask<object?> EvaluateDoWhileAsync(
        DoWhileStatement statement,
        EvaluationEnvironment environment)
    {
        object? last = null;
        bool running;
        do
        {
            _budget.Tick();
            try
            {
                last = await EvaluateStatementAsync(statement.Body, environment).ConfigureAwait(false);
            }
            catch (ContinueSignal)
            {
            }
            catch (BreakSignal)
            {
                break;
            }

            running = ToBoolean(
                await EvaluateExpressionAsync(statement.Condition, environment).ConfigureAwait(false));
        }
        while (running);

        return last;
    }

    private async ValueTask<object?> EvaluateForAsync(
        ForStatement statement,
        EvaluationEnvironment environment)
    {
        EvaluationEnvironment loop = new(environment);
        if (statement.Initializer is not null)
        {
            await EvaluateStatementAsync(statement.Initializer, loop).ConfigureAwait(false);
        }

        object? last = null;
        while (statement.Condition is null ||
               ToBoolean(
                   await EvaluateExpressionAsync(statement.Condition, loop).ConfigureAwait(false)))
        {
            _budget.Tick();
            try
            {
                last = await EvaluateStatementAsync(statement.Body, loop).ConfigureAwait(false);
            }
            catch (ContinueSignal)
            {
            }
            catch (BreakSignal)
            {
                break;
            }

            foreach (ReplExpression iterator in statement.Iterators)
            {
                await EvaluateExpressionAsync(iterator, loop).ConfigureAwait(false);
            }
        }

        return last;
    }

    private async ValueTask<object?> EvaluateForEachAsync(
        ForEachStatement statement,
        EvaluationEnvironment environment)
    {
        object? source = await EvaluateExpressionAsync(statement.Collection, environment).ConfigureAwait(false);
        if (source is not IEnumerable enumerable || source is string)
        {
            throw new InvalidOperationException("The foreach source must be an enumerable sequence.");
        }

        object? last = null;
        foreach (object? item in enumerable)
        {
            _budget.Tick();
            EvaluationEnvironment iteration = new(environment);
            iteration.Declare(
                statement.Name,
                _catalog.ConvertToType(item, statement.Type),
                statement.Type.Name == "var" ? null : statement.Type);
            try
            {
                last = await EvaluateStatementAsync(statement.Body, iteration).ConfigureAwait(false);
            }
            catch (ContinueSignal)
            {
                continue;
            }
            catch (BreakSignal)
            {
                break;
            }
        }

        return last;
    }

    private async ValueTask<object?> EvaluateSwitchAsync(
        SwitchStatement statement,
        EvaluationEnvironment environment)
    {
        object? input = await EvaluateExpressionAsync(statement.Expression, environment).ConfigureAwait(false);
        foreach (SwitchSection section in statement.Sections)
        {
            foreach (ReplPattern label in section.Labels)
            {
                EvaluationEnvironment arm = new(environment);
                if (!await PatternMatchesAsync(label, input, arm).ConfigureAwait(false))
                {
                    continue;
                }

                try
                {
                    object? result = null;
                    foreach (ReplStatement child in section.Statements)
                    {
                        result = await EvaluateStatementAsync(child, arm).ConfigureAwait(false);
                    }

                    return result;
                }
                catch (BreakSignal)
                {
                    return null;
                }
            }
        }

        return null;
    }

    private async ValueTask<object?> EvaluateTryAsync(
        TryStatement statement,
        EvaluationEnvironment environment)
    {
        object? result = null;
        try
        {
            try
            {
                result = await EvaluateStatementAsync(statement.TryBlock, environment).ConfigureAwait(false);
            }
            catch (Exception exception) when (CanCatch(exception))
            {
                Exception candidate = exception is RaiseSignal raised
                    ? raised.Exception
                    : exception;
                CatchClause? matched = statement.Catches.FirstOrDefault(
                    clause => CatchMatches(clause.Type, candidate));
                if (matched is null)
                {
                    throw;
                }

                Exception? previous = _currentException;
                _currentException = candidate;
                try
                {
                    EvaluationEnvironment catchEnvironment = new(environment);
                    if (matched.Name is not null)
                    {
                        catchEnvironment.Declare(
                            matched.Name,
                            candidate,
                            matched.Type);
                    }

                    result = await EvaluateBlockAsync(
                            matched.Body,
                            new EvaluationEnvironment(catchEnvironment))
                        .ConfigureAwait(false);
                }
                finally
                {
                    _currentException = previous;
                }
            }
        }
        finally
        {
            if (statement.FinallyBlock is not null)
            {
                await EvaluateStatementAsync(statement.FinallyBlock, environment).ConfigureAwait(false);
            }
        }

        return result;
    }

    private async ValueTask<object?> EvaluateExpressionAsync(
        ReplExpression expression,
        EvaluationEnvironment environment)
    {
        _budget.Tick();
        switch (expression)
        {
            case LiteralExpression literal:
                return literal.Value;
            case IdentifierExpression identifier:
                if (environment.TryGet(identifier.Name, out object? variable))
                {
                    return variable;
                }

                if (_catalog.TryResolveStatic(identifier.Name, out object? staticType))
                {
                    return staticType;
                }

                throw new InvalidOperationException($"The name '{identifier.Name}' is not defined.");
            case InterpolatedStringExpression interpolation:
                return await EvaluateInterpolationAsync(interpolation, environment).ConfigureAwait(false);
            case UnaryExpression unary:
                return await EvaluateUnaryAsync(unary, environment).ConfigureAwait(false);
            case BinaryExpression binary:
                return await EvaluateBinaryAsync(binary, environment).ConfigureAwait(false);
            case ConditionalExpression conditional:
                return ToBoolean(
                    await EvaluateExpressionAsync(conditional.Condition, environment).ConfigureAwait(false))
                    ? await EvaluateExpressionAsync(conditional.WhenTrue, environment).ConfigureAwait(false)
                    : await EvaluateExpressionAsync(conditional.WhenFalse, environment).ConfigureAwait(false);
            case AssignmentExpression assignment:
                return await EvaluateAssignmentAsync(assignment, environment).ConfigureAwait(false);
            case IncrementExpression increment:
                return await EvaluateIncrementAsync(increment, environment).ConfigureAwait(false);
            case MemberExpression member:
                return await EvaluateMemberAsync(member, environment).ConfigureAwait(false);
            case IndexExpression index:
                return await EvaluateIndexAsync(index, environment).ConfigureAwait(false);
            case InvocationExpression invocation:
                return await EvaluateInvocationAsync(invocation, environment).ConfigureAwait(false);
            case TypeOfExpression typeOf:
                return _catalog.GetAllowedType(typeOf.Type);
            case NameOfExpression nameOf:
                return nameofTarget(nameOf.Target);
            case CastExpression cast:
                return _catalog.ConvertToType(
                    await EvaluateExpressionAsync(cast.Operand, environment).ConfigureAwait(false),
                    cast.Type);
            case IsExpression isExpression:
                return await EvaluateIsAsync(isExpression, environment).ConfigureAwait(false);
            case AsExpression asExpression:
                object? asValue = await EvaluateExpressionAsync(asExpression.Operand, environment).ConfigureAwait(false);
                return _catalog.MatchesType(asValue, asExpression.Type) ? asValue : null;
            case TupleExpression tuple:
                List<object?> tupleValues = [];
                foreach (ReplExpression item in tuple.Items)
                {
                    tupleValues.Add(await EvaluateExpressionAsync(item, environment).ConfigureAwait(false));
                }

                return RuntimeTuple.Create(tupleValues);
            case NewExpression creation:
                return await EvaluateNewAsync(creation, environment).ConfigureAwait(false);
            case ArrayCreationExpression array:
                return await EvaluateArrayAsync(array, environment).ConfigureAwait(false);
            case CollectionExpression collection:
                List<object?> list = [];
                foreach (ReplExpression item in collection.Items)
                {
                    list.Add(await EvaluateExpressionAsync(item, environment).ConfigureAwait(false));
                }

                return list;
            case LambdaExpression lambda:
                return CreateScriptFunction(
                    lambda.Parameters,
                    lambda.BlockBody,
                    lambda.ExpressionBody,
                    lambda.IsAsync,
                    environment);
            case AwaitExpression awaitExpression:
                return await AwaitValueAsync(
                        await EvaluateExpressionAsync(awaitExpression.Operand, environment).ConfigureAwait(false),
                        _budget.CancellationToken)
                    .ConfigureAwait(false);
            case RangeExpression range:
                Index startIndex = range.Start is null
                    ? Index.Start
                    : await EvaluateRangeIndexAsync(range.Start, environment).ConfigureAwait(false);
                Index endIndex = range.End is null
                    ? Index.End
                    : await EvaluateRangeIndexAsync(range.End, environment).ConfigureAwait(false);
                return startIndex..endIndex;
            case SwitchExpression switchExpression:
                return await EvaluateSwitchExpressionAsync(switchExpression, environment).ConfigureAwait(false);
            default:
                throw new InvalidOperationException("The expression is not supported.");
        }
    }

    private async ValueTask<object?> EvaluateUnaryAsync(
        UnaryExpression unary,
        EvaluationEnvironment environment)
    {
        object? value = await EvaluateExpressionAsync(unary.Operand, environment).ConfigureAwait(false);
        return unary.Operator switch
        {
            "+" => value,
            "-" => Numeric.Negate(value),
            "!" => !ToBoolean(value),
            "~" => value is long ? ~Convert.ToInt64(value, CultureInfo.InvariantCulture)
                : ~Convert.ToInt32(value, CultureInfo.InvariantCulture),
            "^" => Index.FromEnd(Convert.ToInt32(value, CultureInfo.InvariantCulture)),
            _ => throw new InvalidOperationException($"The unary operator '{unary.Operator}' is not allowed.")
        };
    }

    private async ValueTask<object?> EvaluateBinaryAsync(
        BinaryExpression binary,
        EvaluationEnvironment environment)
    {
        if (binary.Operator == "&&")
        {
            return ToBoolean(await EvaluateExpressionAsync(binary.Left, environment).ConfigureAwait(false)) &&
                ToBoolean(await EvaluateExpressionAsync(binary.Right, environment).ConfigureAwait(false));
        }

        if (binary.Operator == "||")
        {
            return ToBoolean(await EvaluateExpressionAsync(binary.Left, environment).ConfigureAwait(false)) ||
                ToBoolean(await EvaluateExpressionAsync(binary.Right, environment).ConfigureAwait(false));
        }

        if (binary.Operator == "??")
        {
            object? left = await EvaluateExpressionAsync(binary.Left, environment).ConfigureAwait(false);
            return left ?? await EvaluateExpressionAsync(binary.Right, environment).ConfigureAwait(false);
        }

        object? leftValue = await EvaluateExpressionAsync(binary.Left, environment).ConfigureAwait(false);
        object? rightValue = await EvaluateExpressionAsync(binary.Right, environment).ConfigureAwait(false);
        return binary.Operator switch
        {
            "+" => Add(leftValue, rightValue),
            "-" => Numeric.Subtract(leftValue, rightValue),
            "*" => Numeric.Multiply(leftValue, rightValue),
            "/" => Numeric.Divide(leftValue, rightValue),
            "%" => Numeric.Modulo(leftValue, rightValue),
            "==" => ValuesEqual(leftValue, rightValue),
            "!=" => !ValuesEqual(leftValue, rightValue),
            "<" => Compare(leftValue, rightValue) < 0,
            ">" => Compare(leftValue, rightValue) > 0,
            "<=" => Compare(leftValue, rightValue) <= 0,
            ">=" => Compare(leftValue, rightValue) >= 0,
            "&" => Bitwise(leftValue, rightValue, static (a, b) => a & b),
            "|" => Bitwise(leftValue, rightValue, static (a, b) => a | b),
            "^" => Bitwise(leftValue, rightValue, static (a, b) => a ^ b),
            "<<" => Shift(leftValue, rightValue, leftShift: true),
            ">>" => Shift(leftValue, rightValue, leftShift: false),
            ">>>" => ShiftUnsigned(leftValue, rightValue),
            _ => throw new InvalidOperationException($"The binary operator '{binary.Operator}' is not allowed.")
        };
    }

    private async ValueTask<object?> EvaluateAssignmentAsync(
        AssignmentExpression assignment,
        EvaluationEnvironment environment)
    {
        if (assignment.Operator == "??=")
        {
            object? current = await EvaluateExpressionAsync(assignment.Target, environment).ConfigureAwait(false);
            if (current is not null)
            {
                return current;
            }
        }

        object? newValue = await EvaluateExpressionAsync(assignment.Value, environment).ConfigureAwait(false);
        if (assignment.Operator is not "=" and not "??=")
        {
            object? oldValue = await EvaluateExpressionAsync(assignment.Target, environment).ConfigureAwait(false);
            string binary = assignment.Operator[..^1];
            newValue = ApplyBinary(binary, oldValue, newValue);
        }

        await SetTargetAsync(assignment.Target, newValue, environment).ConfigureAwait(false);
        return newValue;
    }

    private async ValueTask<object?> EvaluateIncrementAsync(
        IncrementExpression increment,
        EvaluationEnvironment environment)
    {
        object? oldValue = await EvaluateExpressionAsync(increment.Operand, environment).ConfigureAwait(false);
        object? newValue = increment.Operator == "++"
            ? Add(oldValue, 1)
            : Numeric.Subtract(oldValue, 1);
        await SetTargetAsync(increment.Operand, newValue, environment).ConfigureAwait(false);
        return increment.IsPrefix ? newValue : oldValue;
    }

    private async ValueTask<object?> EvaluateMemberAsync(
        MemberExpression member,
        EvaluationEnvironment environment)
    {
        object? receiver = await EvaluateExpressionAsync(member.Receiver, environment).ConfigureAwait(false);
        if (receiver is null && member.IsConditional)
        {
            return null;
        }

        if (receiver is JazToolGroup group && group.Tools.TryGetValue(member.Name, out JazTool? tool))
        {
            return tool;
        }

        if (receiver is not null && TryGetTupleItem(receiver, member.Name, out object? tupleValue))
        {
            return tupleValue;
        }

        return _catalog.GetMember(
            receiver,
            member.Name,
            member.TypeArguments.Select(RuntimeCatalog.FormatType).ToArray());
    }

    private async ValueTask<object?> EvaluateIndexAsync(
        IndexExpression index,
        EvaluationEnvironment environment)
    {
        object? receiver = await EvaluateExpressionAsync(index.Receiver, environment).ConfigureAwait(false);
        if (receiver is null && index.IsConditional)
        {
            return null;
        }

        List<object?> arguments = [];
        foreach (ReplExpression argument in index.Arguments)
        {
            arguments.Add(await EvaluateExpressionAsync(argument, environment).ConfigureAwait(false));
        }

        if (receiver is string text && arguments.Count == 1 && arguments[0] is Index fromEnd)
        {
            return text[fromEnd];
        }

        if (receiver is string textRange && arguments.Count == 1 && arguments[0] is Range range)
        {
            return textRange[range];
        }

        if (arguments.Count == 1 && arguments[0] is Range arrayRange)
        {
            if (receiver is Array array)
            {
                (int Offset, int Length) slice = arrayRange.GetOffsetAndLength(array.Length);
                return CreateSlice(array, slice.Offset, slice.Length);
            }

            if (receiver is IList list)
            {
                (int Offset, int Length) listSlice = arrayRange.GetOffsetAndLength(list.Count);
                return RuntimeCatalog.ToObjects(list).Skip(listSlice.Offset).Take(listSlice.Length).ToList();
            }
        }

        if (receiver is Array value && arguments.Count == 1 && arguments[0] is Index arrayIndex)
        {
            return value.GetValue(arrayIndex.GetOffset(value.Length));
        }

        if (receiver is IList valueList && arguments.Count == 1 && arguments[0] is Index listIndex)
        {
            return valueList[listIndex.GetOffset(valueList.Count)];
        }

        return _catalog.GetIndex(receiver, arguments);
    }

    private async ValueTask<object?> EvaluateInvocationAsync(
        InvocationExpression invocation,
        EvaluationEnvironment environment)
    {
        if (invocation.Callee is IdentifierExpression { Name: "print" })
        {
            IReadOnlyList<RuntimeArgument> printArguments =
                await EvaluateArgumentsAsync(invocation.Arguments, environment).ConfigureAwait(false);
            RequireCatalog("print");
            Console.WriteLine(string.Join(" ", printArguments.Select(
                static argument => ReplText.Of(argument.Value))));
            return null;
        }

        if (invocation.Callee is MemberExpression member)
        {
            object? receiver = await EvaluateExpressionAsync(member.Receiver, environment).ConfigureAwait(false);
            if (receiver is null && member.IsConditional)
            {
                return null;
            }

            IReadOnlyList<RuntimeArgument> arguments =
                await EvaluateArgumentsAsync(invocation.Arguments, environment).ConfigureAwait(false);
            if (receiver is JazToolGroup group)
            {
                return await InvokeToolAsync(
                        group[member.Name],
                        arguments,
                        _budget.CancellationToken)
                    .ConfigureAwait(false);
            }

            return await _catalog.InvokeMemberAsync(
                    receiver,
                    member.Name,
                    arguments,
                    member.TypeArguments.Select(RuntimeCatalog.FormatType).ToArray(),
                    _budget.CancellationToken)
                .ConfigureAwait(false);
        }

        object? callee = await EvaluateExpressionAsync(invocation.Callee, environment).ConfigureAwait(false);
        IReadOnlyList<RuntimeArgument> runtimeArguments =
            await EvaluateArgumentsAsync(invocation.Arguments, environment).ConfigureAwait(false);
        return callee switch
        {
            ScriptFunction function => await function.InvokeAsync(
                runtimeArguments.Select(static argument => argument.Value).ToArray(),
                _budget.CancellationToken).ConfigureAwait(false),
            JazTool tool => await InvokeToolAsync(tool, runtimeArguments, _budget.CancellationToken).ConfigureAwait(false),
            SubinvokeBinding binding => binding.ExecutionMode == ReplExecutionMode.Asynchronous
                ? new ReplAwaitable(token => binding.InvokeAsync(
                    CreateSubinvokeRequest(runtimeArguments),
                    token))
                : await binding.InvokeAsync(
                    CreateSubinvokeRequest(runtimeArguments),
                    _budget.CancellationToken).ConfigureAwait(false),
            GatherFunction => await InvokeGatherAsync(runtimeArguments, _budget.CancellationToken).ConfigureAwait(false),
            _ => throw new InvalidOperationException("The target cannot be invoked.")
        };
    }

    private async ValueTask<IReadOnlyList<RuntimeArgument>> EvaluateArgumentsAsync(
        IReadOnlyList<CallArgument> arguments,
        EvaluationEnvironment environment)
    {
        List<RuntimeArgument> result = [];
        foreach (CallArgument argument in arguments)
        {
            if (argument.Direction == ArgumentDirection.Value)
            {
                result.Add(new RuntimeArgument(
                    await EvaluateExpressionAsync(
                        argument.Value ?? throw new InvalidOperationException("An argument is missing."),
                        environment).ConfigureAwait(false),
                    argument.Name));
                continue;
            }

            string name = argument.OutVariableName
                ?? throw new InvalidOperationException("An out argument is missing its variable name.");
            VariableCell target;
            if (argument.Direction == ArgumentDirection.OutDeclaration)
            {
                DeclareBinding(environment, name, null);
                target = environment.GetCell(name);
            }
            else
            {
                target = environment.GetCell(name);
                if (target.IsProtected)
                {
                    throw new ReplInputConflictException($"Cannot assign protected input '{name}'.");
                }
            }

            result.Add(new RuntimeArgument(
                null,
                argument.Name,
                RuntimeArgumentDirection.Out,
                value => target.Value = target.Type is null
                    ? value
                    : _catalog.ConvertToType(value, target.Type)));
        }

        return result;
    }

    private async ValueTask<object?> EvaluateIsAsync(
        IsExpression expression,
        EvaluationEnvironment environment)
    {
        object? value = await EvaluateExpressionAsync(expression.Operand, environment).ConfigureAwait(false);
        bool matched = await PatternMatchesAsync(expression.Pattern, value, environment).ConfigureAwait(false);
        return expression.IsNegated ? !matched : matched;
    }

    private async ValueTask<bool> PatternMatchesAsync(
        ReplPattern pattern,
        object? value,
        EvaluationEnvironment environment)
    {
        switch (pattern)
        {
            case DiscardPattern:
                return true;
            case ConstantPattern constant:
                return ValuesEqual(
                    value,
                    await EvaluateExpressionAsync(constant.Expression, environment).ConfigureAwait(false));
            case TypePattern type:
                if (!_catalog.MatchesType(value, type.Type))
                {
                    return false;
                }

                if (type.VariableName is not null)
                {
                    DeclareBinding(environment, type.VariableName, value, type.Type);
                }

                return true;
            default:
                return false;
        }
    }

    private async ValueTask<object?> EvaluateNewAsync(
        NewExpression creation,
        EvaluationEnvironment environment)
    {
        List<object?> arguments = [];
        foreach (CallArgument argument in creation.Arguments)
        {
            arguments.Add(
                await EvaluateExpressionAsync(
                    argument.Value ?? throw new InvalidOperationException("Constructor arguments cannot be out arguments."),
                    environment).ConfigureAwait(false));
        }

        object? result = _catalog.CreateValue(creation.Type.Name, creation.Type.TypeArguments, arguments);
        foreach (InitializerItem item in creation.Initializer)
        {
            object? value = await EvaluateExpressionAsync(item.Value, environment).ConfigureAwait(false);
            if (item.Kind == InitializerKind.IndexAssignment)
            {
                object? key = await EvaluateExpressionAsync(
                    item.Key ?? throw new InvalidOperationException("The initializer key is missing."),
                    environment).ConfigureAwait(false);
                _catalog.SetIndex(result, [key], value);
            }
            else if (item.Kind == InitializerKind.Pair)
            {
                object? key = await EvaluateExpressionAsync(
                    item.Key ?? throw new InvalidOperationException("The initializer key is missing."),
                    environment).ConfigureAwait(false);
                if (result is not IDictionary dictionary)
                {
                    throw new InvalidOperationException("Pair initializers require a dictionary.");
                }

                dictionary.Add(key!, value);
            }
            else if (result is IList list)
            {
                list.Add(value);
            }
            else
            {
                throw new InvalidOperationException("The created type does not accept collection initializers.");
            }
        }

        return result;
    }

    private async ValueTask<object?> EvaluateArrayAsync(
        ArrayCreationExpression creation,
        EvaluationEnvironment environment)
    {
        List<int> lengths = [];
        foreach (ReplExpression length in creation.Lengths)
        {
            lengths.Add(Convert.ToInt32(
                await EvaluateExpressionAsync(length, environment).ConfigureAwait(false),
                CultureInfo.InvariantCulture));
        }

        List<object?> values = [];
        foreach (ReplExpression item in creation.Initializer)
        {
            values.Add(await EvaluateExpressionAsync(item, environment).ConfigureAwait(false));
        }

        ReplTypeSyntax? elementType = creation.ElementType;
        if (elementType is null && values.Count > 0)
        {
            elementType = InferType(values[0]);
        }

        return _catalog.CreateArray(elementType, values, lengths);
    }

    private async ValueTask<object?> EvaluateSwitchExpressionAsync(
        SwitchExpression expression,
        EvaluationEnvironment environment)
    {
        object? input = await EvaluateExpressionAsync(expression.Operand, environment).ConfigureAwait(false);
        foreach (SwitchArm arm in expression.Arms)
        {
            EvaluationEnvironment armEnvironment = new(environment);
            if (!await PatternMatchesAsync(arm.Pattern, input, armEnvironment).ConfigureAwait(false))
            {
                continue;
            }

            if (arm.Guard is not null &&
                !ToBoolean(await EvaluateExpressionAsync(arm.Guard, armEnvironment).ConfigureAwait(false)))
            {
                continue;
            }

            return await EvaluateExpressionAsync(arm.Result, armEnvironment).ConfigureAwait(false);
        }

        throw new InvalidOperationException("The switch expression did not match an arm.");
    }

    private async ValueTask<string> EvaluateInterpolationAsync(
        InterpolatedStringExpression interpolation,
        EvaluationEnvironment environment)
    {
        StringBuilder builder = new();
        foreach (InterpolationPart part in interpolation.Parts)
        {
            if (part.Expression is null)
            {
                builder.Append(part.Text);
                continue;
            }

            object? value = await EvaluateExpressionAsync(part.Expression, environment).ConfigureAwait(false);
            if (part.Format is null || value is null)
            {
                builder.Append(ReplText.Of(value));
                continue;
            }

            builder.Append(value is IFormattable formattable
                ? formattable.ToString(part.Format, CultureInfo.InvariantCulture)
                : ReplText.Of(value));
        }

        return builder.ToString();
    }

    private ScriptFunction CreateScriptFunction(
        IReadOnlyList<ParameterSyntax> parameters,
        BlockStatement? blockBody,
        ReplExpression? expressionBody,
        bool isAsync,
        EvaluationEnvironment closure)
    {
        return new ScriptFunction(async (arguments, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (Interlocked.Increment(ref _functionDepth) > 1024)
            {
                Interlocked.Decrement(ref _functionDepth);
                throw new RecursionLimitException(
                    "The script exceeded the local function recursion limit.");
            }

            try
            {
                if (arguments.Count != parameters.Count)
                {
                    throw new ArgumentException(
                        $"The function expects {parameters.Count} arguments, but received {arguments.Count}.");
                }

                EvaluationEnvironment call = new(closure);
                for (int index = 0; index < parameters.Count; index++)
                {
                    call.Declare(
                        parameters[index].Name,
                        parameters[index].Type is null
                            ? arguments[index]
                            : _catalog.ConvertToType(arguments[index], parameters[index].Type),
                        parameters[index].Type);
                }

                try
                {
                    if (expressionBody is not null)
                    {
                        return await EvaluateExpressionAsync(expressionBody, call).ConfigureAwait(false);
                    }

                    if (blockBody is not null)
                    {
                        await EvaluateBlockAsync(blockBody, new EvaluationEnvironment(call)).ConfigureAwait(false);
                    }

                    return null;
                }
                catch (ReturnSignal returnSignal)
                {
                    return returnSignal.Value;
                }
            }
            finally
            {
                Interlocked.Decrement(ref _functionDepth);
            }
        });
    }

    private void BindLocalFunction(
        LocalFunctionStatement function,
        EvaluationEnvironment environment)
    {
        ScriptFunction value = CreateScriptFunction(
            function.Parameters,
            function.BlockBody,
            function.ExpressionBody,
            function.IsAsync,
            environment);
        DeclareBinding(environment, function.Name, value);
    }

    private void DeclareBinding(
        EvaluationEnvironment environment,
        string name,
        object? value,
        ReplTypeSyntax? type = null)
    {
        bool rootDeclaration = BeginDeclaration(environment, name);
        CompleteDeclaration(environment, name, value, type, rootDeclaration);
    }

    private bool BeginDeclaration(
        EvaluationEnvironment environment,
        string name)
    {
        if (!ReferenceEquals(environment, _state.Root))
        {
            return false;
        }

        if (environment.TryGetLocal(name, out VariableCell? cell) &&
            cell!.IsProtected)
        {
            throw new ReplInputConflictException(
                $"Cannot declare protected input '{name}'.");
        }

        if (!_declaredInCurrentSubmission.Add(name))
        {
            throw new InvalidOperationException(
                $"The name '{name}' is already declared in this scope.");
        }

        return true;
    }

    private static void CompleteDeclaration(
        EvaluationEnvironment environment,
        string name,
        object? value,
        ReplTypeSyntax? type,
        bool rootDeclaration)
    {
        if (rootDeclaration)
        {
            environment.DeclareOrReplace(name, value, type);
            return;
        }

        environment.Declare(name, value, type);
    }

    private async ValueTask SetTargetAsync(
        ReplExpression target,
        object? value,
        EvaluationEnvironment environment)
    {
        switch (target)
        {
            case IdentifierExpression identifier:
                VariableCell cell = environment.GetCell(identifier.Name);
                if (cell.IsProtected)
                {
                    throw new ReplInputConflictException(
                        $"Cannot assign protected input '{identifier.Name}'.");
                }

                cell.Value = cell.Type is null ? value : _catalog.ConvertToType(value, cell.Type);
                return;
            case IndexExpression index:
                object? receiver =
                    await EvaluateExpressionAsync(index.Receiver, environment).ConfigureAwait(false);
                List<object?> arguments = [];
                foreach (ReplExpression argument in index.Arguments)
                {
                    arguments.Add(await EvaluateExpressionAsync(argument, environment).ConfigureAwait(false));
                }

                NormalizeIndexArguments(receiver, arguments);
                _catalog.SetIndex(receiver, arguments, value);
                return;
            default:
                throw new InvalidOperationException("The assignment target is not writable.");
        }
    }

    private static async ValueTask<object?> InvokeToolAsync(
        JazTool tool,
        IReadOnlyList<RuntimeArgument> arguments,
        CancellationToken token)
    {
        Dictionary<string, object?> values = new(StringComparer.Ordinal);
        int position = 0;
        foreach (RuntimeArgument argument in arguments)
        {
            if (argument.Name is not null)
            {
                if (!values.TryAdd(argument.Name, argument.Value))
                {
                    throw new ArgumentException($"The tool argument '{argument.Name}' was specified more than once.");
                }

                continue;
            }

            if (position >= tool.Parameters.Count)
            {
                throw new ArgumentException($"Too many positional arguments for tool '{tool.Name}'.");
            }

            string name = tool.Parameters[position++].Name;
            if (!values.TryAdd(name, argument.Value))
            {
                throw new ArgumentException($"The tool argument '{name}' was specified more than once.");
            }
        }

        return await tool.InvokeAsync(new JazToolCall(tool.Name, values), token).ConfigureAwait(false);
    }

    private async ValueTask<Index> EvaluateRangeIndexAsync(
        ReplExpression expression,
        EvaluationEnvironment environment)
    {
        object? value = await EvaluateExpressionAsync(expression, environment).ConfigureAwait(false);
        return value is Index index
            ? index
            : Index.FromStart(Convert.ToInt32(value, CultureInfo.InvariantCulture));
    }

    private static InvokeRequest CreateSubinvokeRequest(
        IReadOnlyList<RuntimeArgument> arguments)
    {
        Dictionary<string, object?> values = new(StringComparer.Ordinal);
        foreach (RuntimeArgument argument in arguments)
        {
            if (argument.Name is null)
            {
                if (arguments.Count == 1 && argument.Value is IReadOnlyDictionary<string, object?> dictionary)
                {
                    return new InvokeRequest(dictionary);
                }

                if (arguments.Count == 1 && argument.Value is IDictionary oldDictionary)
                {
                    foreach (DictionaryEntry entry in oldDictionary)
                    {
                        values[Convert.ToString(entry.Key, CultureInfo.InvariantCulture)
                               ?? throw new ArgumentException("Sub-invoke input names must be strings.")] = entry.Value;
                    }

                    return new InvokeRequest(values);
                }

                throw new ArgumentException(
                    "A sub-invoke accepts named inputs or one dictionary input.");
            }

            if (!values.TryAdd(argument.Name, argument.Value))
            {
                throw new ArgumentException($"The sub-invoke input '{argument.Name}' was specified twice.");
            }
        }

        return new InvokeRequest(values);
    }

    private static async ValueTask<object?> InvokeGatherAsync(
        IReadOnlyList<RuntimeArgument> arguments,
        CancellationToken cancellationToken)
    {
        List<Func<CancellationToken, ValueTask<object?>>> operations = [];
        foreach (RuntimeArgument argument in arguments)
        {
            object? value = argument.Value;
            operations.Add(value switch
            {
                ReplAwaitable awaitable => awaitable.InvokeAsync,
                ScriptFunction function => token => function.InvokeAsync([], token),
                Task<object?> task => _ => new ValueTask<object?>(task),
                Task task => async _ =>
                {
                    await task.ConfigureAwait(false);
                    return null;
                },
                _ => _ => new ValueTask<object?>(value)
            });
        }

        return await GatherBinding.GatherAsync(operations, cancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask<object?> AwaitValueAsync(
        object? value,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (value)
        {
            case null:
                return null;
            case ReplAwaitable awaitable:
                return await awaitable.InvokeAsync(cancellationToken).ConfigureAwait(false);
            case Task<object?> task:
                return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
            case Task task:
                await task.WaitAsync(cancellationToken).ConfigureAwait(false);
                return null;
            case ValueTask<object?> valueTask:
                return await valueTask.AsTask().WaitAsync(cancellationToken).ConfigureAwait(false);
            default:
                return value;
        }
    }

    private void RequireCatalog(string name)
    {
        if (!_catalog.IsAllowed(name))
        {
            throw new InvalidOperationException($"The API '{name}' is not allowed.");
        }
    }

    private object ApplyBinary(string operation, object? left, object? right) =>
        operation switch
        {
            "+" => Add(left, right)!,
            "-" => Numeric.Subtract(left, right)!,
            "*" => Numeric.Multiply(left, right)!,
            "/" => Numeric.Divide(left, right)!,
            "%" => Numeric.Modulo(left, right)!,
            _ => throw new InvalidOperationException($"The assignment operator '{operation}=' is not allowed.")
        };

    private static object? Add(object? left, object? right)
    {
        if (left is DateTime dateTime && right is TimeSpan dateSpan)
        {
            return dateTime + dateSpan;
        }

        if (left is TimeSpan leftSpan && right is TimeSpan rightSpan)
        {
            return leftSpan + rightSpan;
        }

        return Numeric.Add(left, right);
    }

    private static object Bitwise(
        object? left,
        object? right,
        Func<long, long, long> operation)
    {
        if (left is bool leftBool && right is bool rightBool)
        {
            return operation(leftBool ? 1 : 0, rightBool ? 1 : 0) != 0;
        }

        if (left is long || right is long)
        {
            return operation(
                Convert.ToInt64(left, CultureInfo.InvariantCulture),
                Convert.ToInt64(right, CultureInfo.InvariantCulture));
        }

        return Convert.ToInt32(
            operation(
                Convert.ToInt64(left, CultureInfo.InvariantCulture),
                Convert.ToInt64(right, CultureInfo.InvariantCulture)),
            CultureInfo.InvariantCulture);
    }

    private static object Shift(object? left, object? right, bool leftShift)
    {
        int count = Convert.ToInt32(right, CultureInfo.InvariantCulture);
        return left is long longValue
            ? leftShift ? longValue << count : longValue >> count
            : leftShift
                ? Convert.ToInt32(left, CultureInfo.InvariantCulture) << count
                : Convert.ToInt32(left, CultureInfo.InvariantCulture) >> count;
    }

    private static object ShiftUnsigned(object? left, object? right)
    {
        int count = Convert.ToInt32(right, CultureInfo.InvariantCulture);
        return left is long longValue
            ? longValue >>> count
            : Convert.ToInt32(left, CultureInfo.InvariantCulture) >>> count;
    }

    private static bool ValuesEqual(object? left, object? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        if (IsNumeric(left) && IsNumeric(right))
        {
            try
            {
                return Convert.ToDecimal(left, CultureInfo.InvariantCulture) ==
                    Convert.ToDecimal(right, CultureInfo.InvariantCulture);
            }
            catch (OverflowException)
            {
            }
        }

        return left.Equals(right);
    }

    private static int Compare(object? left, object? right)
    {
        if (left is null)
        {
            return right is null ? 0 : -1;
        }

        if (right is null)
        {
            return 1;
        }

        if (IsNumeric(left) && IsNumeric(right))
        {
            try
            {
                return Convert.ToDecimal(left, CultureInfo.InvariantCulture)
                    .CompareTo(Convert.ToDecimal(right, CultureInfo.InvariantCulture));
            }
            catch (OverflowException)
            {
            }
        }

        return left is IComparable comparable
            ? comparable.CompareTo(right)
            : StringComparer.Ordinal.Compare(
                Convert.ToString(left, CultureInfo.InvariantCulture),
                Convert.ToString(right, CultureInfo.InvariantCulture));
    }

    private static bool IsNumeric(object? value) =>
        value is byte or sbyte or short or ushort or int or uint or long or ulong
            or float or double or decimal;

    private static bool ToBoolean(object? value) =>
        value is bool boolean
            ? boolean
            : throw new InvalidCastException("A Boolean value is required.");

    private static object? DefaultValue(ReplTypeSyntax type)
    {
        if (type.IsNullable || type.ArrayRank > 0 || type.Name is "var" or "object" or "string"
            or "JsonNode" or "JsonObject" or "JsonArray" or "JsonValue"
            or "List" or "Dictionary")
        {
            return null;
        }

        return type.Name switch
        {
            "bool" => false,
            "char" => '\0',
            "byte" => (byte)0,
            "sbyte" => (sbyte)0,
            "short" => (short)0,
            "ushort" => (ushort)0,
            "int" => 0,
            "uint" => 0U,
            "long" => 0L,
            "ulong" => 0UL,
            "float" => 0F,
            "double" => 0D,
            "decimal" => 0M,
            "DateTime" => default(DateTime),
            "DateTimeOffset" => default(DateTimeOffset),
            "TimeSpan" => default(TimeSpan),
            "Guid" => default(Guid),
            _ => null
        };
    }

    private static ReplTypeSyntax InferType(object? value) =>
        new(
            value switch
            {
                int => "int",
                long => "long",
                double or float => "double",
                decimal => "decimal",
                bool => "bool",
                char => "char",
                string => "string",
                _ => "object"
            },
            [],
            0,
            false,
            global::Jaz.Repl.Lexing.SourceSpan.Empty);

    private static string nameofTarget(ReplExpression expression) => expression switch
    {
        IdentifierExpression identifier => identifier.Name,
        MemberExpression member => member.Name,
        InvocationExpression invocation => nameofTarget(invocation.Callee),
        _ => throw new InvalidOperationException("The nameof operand is not a name.")
    };

    private static bool CanCatch(Exception exception)
    {
        Exception candidate = exception is RaiseSignal raised
            ? raised.Exception
            : exception;
        return !JazExceptions.IsFatal(candidate) &&
            exception is not ReturnSignal
                and not BreakSignal
                and not ContinueSignal;
    }

    private bool CatchMatches(ReplTypeSyntax? type, Exception exception) =>
        type is null || type.Name is "Exception" ||
        _catalog.MatchesType(exception, type);

    private static void NormalizeIndexArguments(
        object? receiver,
        List<object?> arguments)
    {
        int? length = receiver switch
        {
            string text => text.Length,
            Array array => array.Length,
            IList list => list.Count,
            JsonArray json => json.Count,
            _ => null
        };
        if (length is int count &&
            arguments.Count == 1 &&
            arguments[0] is Index index)
        {
            arguments[0] = index.GetOffset(count);
        }
    }

    private static Array CreateSlice(Array array, int offset, int length)
    {
        Array result = array switch
        {
            int[] => new int[length],
            long[] => new long[length],
            double[] => new double[length],
            decimal[] => new decimal[length],
            bool[] => new bool[length],
            char[] => new char[length],
            string?[] => new string?[length],
            _ => new object?[length]
        };
        Array.Copy(array, offset, result, 0, length);
        return result;
    }

    private static bool TryGetTupleItem(object value, string name, out object? item)
    {
        item = null;
        if (!name.StartsWith("Item", StringComparison.Ordinal) ||
            !int.TryParse(name.AsSpan(4), out int index) ||
            index is < 1 or > 7)
        {
            return false;
        }

        item = value switch
        {
            ValueTuple<object?> tuple => index == 1 ? tuple.Item1 : null,
            ValueTuple<object?, object?> tuple => index switch
            {
                1 => tuple.Item1,
                2 => tuple.Item2,
                _ => null
            },
            ValueTuple<object?, object?, object?> tuple => index switch
            {
                1 => tuple.Item1,
                2 => tuple.Item2,
                3 => tuple.Item3,
                _ => null
            },
            ValueTuple<object?, object?, object?, object?> tuple => index switch
            {
                1 => tuple.Item1,
                2 => tuple.Item2,
                3 => tuple.Item3,
                4 => tuple.Item4,
                _ => null
            },
            ValueTuple<object?, object?, object?, object?, object?> tuple => index switch
            {
                1 => tuple.Item1,
                2 => tuple.Item2,
                3 => tuple.Item3,
                4 => tuple.Item4,
                5 => tuple.Item5,
                _ => null
            },
            ValueTuple<object?, object?, object?, object?, object?, object?> tuple => index switch
            {
                1 => tuple.Item1,
                2 => tuple.Item2,
                3 => tuple.Item3,
                4 => tuple.Item4,
                5 => tuple.Item5,
                6 => tuple.Item6,
                _ => null
            },
            ValueTuple<object?, object?, object?, object?, object?, object?, object?> tuple => index switch
            {
                1 => tuple.Item1,
                2 => tuple.Item2,
                3 => tuple.Item3,
                4 => tuple.Item4,
                5 => tuple.Item5,
                6 => tuple.Item6,
                7 => tuple.Item7,
                _ => null
            },
            _ => null
        };
        return true;
    }
}
