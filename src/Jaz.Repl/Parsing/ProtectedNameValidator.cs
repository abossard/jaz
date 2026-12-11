using Jaz.Repl.Ast;

namespace Jaz.Repl.Parsing;

internal sealed class ProtectedNameValidator
{
    private readonly HashSet<string> _protectedNames;

    public ProtectedNameValidator(IEnumerable<string> protectedNames) =>
        _protectedNames = protectedNames.ToHashSet(StringComparer.Ordinal);

    public void Validate(ReplProgram program)
    {
        foreach (ReplStatement statement in program.Statements)
        {
            Visit(statement);
        }
    }

    private void Visit(ReplStatement statement)
    {
        switch (statement)
        {
            case BlockStatement block:
                foreach (ReplStatement child in block.Statements)
                {
                    Visit(child);
                }

                break;
            case ExpressionStatement expression:
                Visit(expression.Expression);
                break;
            case DeclarationStatement declaration:
                foreach (VariableDeclarator item in declaration.Declarators)
                {
                    Reject(item.Name, item.Span, "declare");
                    if (item.Initializer is not null)
                    {
                        Visit(item.Initializer);
                    }
                }

                break;
            case IfStatement item:
                Visit(item.Condition);
                Visit(item.Then);
                if (item.Else is not null)
                {
                    Visit(item.Else);
                }

                break;
            case WhileStatement item:
                Visit(item.Condition);
                Visit(item.Body);
                break;
            case DoWhileStatement item:
                Visit(item.Body);
                Visit(item.Condition);
                break;
            case ForStatement item:
                if (item.Initializer is not null)
                {
                    Visit(item.Initializer);
                }

                if (item.Condition is not null)
                {
                    Visit(item.Condition);
                }

                foreach (ReplExpression iterator in item.Iterators)
                {
                    Visit(iterator);
                }

                Visit(item.Body);
                break;
            case ForEachStatement item:
                Visit(item.Collection);
                Reject(item.Name, item.Span, "use as a foreach target");
                Visit(item.Body);
                break;
            case SwitchStatement item:
                Visit(item.Expression);
                foreach (SwitchSection section in item.Sections)
                {
                    foreach (ReplPattern label in section.Labels)
                    {
                        Visit(label);
                    }

                    foreach (ReplStatement child in section.Statements)
                    {
                        Visit(child);
                    }
                }

                break;
            case TryStatement item:
                Visit(item.TryBlock);
                foreach (CatchClause clause in item.Catches)
                {
                    if (clause.Name is not null)
                    {
                        Reject(clause.Name, clause.Span, "declare");
                    }

                    Visit(clause.Body);
                }

                if (item.FinallyBlock is not null)
                {
                    Visit(item.FinallyBlock);
                }

                break;
            case ReturnStatement item:
                if (item.Expression is not null)
                {
                    Visit(item.Expression);
                }

                break;
            case ThrowStatement item:
                if (item.Expression is not null)
                {
                    Visit(item.Expression);
                }

                break;
            case LocalFunctionStatement item:
                Reject(item.Name, item.Span, "declare");
                foreach (ParameterSyntax parameter in item.Parameters)
                {
                    Reject(parameter.Name, item.Span, "declare");
                }

                if (item.BlockBody is not null)
                {
                    Visit(item.BlockBody);
                }

                if (item.ExpressionBody is not null)
                {
                    Visit(item.ExpressionBody);
                }

                break;
        }
    }

    private void Visit(ReplExpression expression)
    {
        switch (expression)
        {
            case InterpolatedStringExpression interpolation:
                foreach (InterpolationPart part in interpolation.Parts)
                {
                    if (part.Expression is not null)
                    {
                        Visit(part.Expression);
                    }
                }

                break;
            case UnaryExpression unary:
                Visit(unary.Operand);
                break;
            case BinaryExpression binary:
                Visit(binary.Left);
                Visit(binary.Right);
                break;
            case ConditionalExpression conditional:
                Visit(conditional.Condition);
                Visit(conditional.WhenTrue);
                Visit(conditional.WhenFalse);
                break;
            case AssignmentExpression assignment:
                Visit(assignment.Value);
                RejectTarget(assignment.Target, assignment.Span, "assign");
                break;
            case IncrementExpression increment:
                RejectTarget(increment.Operand, increment.Span, "increment or decrement");
                Visit(increment.Operand);
                break;
            case MemberExpression member:
                Visit(member.Receiver);
                break;
            case IndexExpression index:
                Visit(index.Receiver);
                foreach (ReplExpression argument in index.Arguments)
                {
                    Visit(argument);
                }

                break;
            case InvocationExpression invocation:
                Visit(invocation.Callee);
                foreach (CallArgument argument in invocation.Arguments)
                {
                    if (argument.Value is not null)
                    {
                        Visit(argument.Value);
                    }

                    if (argument.OutVariableName is not null)
                    {
                        Reject(argument.OutVariableName, argument.Span, "assign");
                    }
                }

                break;
            case NameOfExpression nameOf:
                break;
            case CastExpression cast:
                Visit(cast.Operand);
                break;
            case IsExpression isExpression:
                Visit(isExpression.Operand);
                Visit(isExpression.Pattern);
                break;
            case AsExpression asExpression:
                Visit(asExpression.Operand);
                break;
            case TupleExpression tuple:
                foreach (ReplExpression item in tuple.Items)
                {
                    Visit(item);
                }

                break;
            case NewExpression creation:
                foreach (CallArgument argument in creation.Arguments)
                {
                    if (argument.Value is not null)
                    {
                        Visit(argument.Value);
                    }
                }

                foreach (InitializerItem item in creation.Initializer)
                {
                    if (item.Key is not null)
                    {
                        Visit(item.Key);
                    }

                    Visit(item.Value);
                }

                break;
            case ArrayCreationExpression creation:
                foreach (ReplExpression length in creation.Lengths)
                {
                    Visit(length);
                }

                foreach (ReplExpression item in creation.Initializer)
                {
                    Visit(item);
                }

                break;
            case CollectionExpression collection:
                foreach (ReplExpression item in collection.Items)
                {
                    Visit(item);
                }

                break;
            case LambdaExpression lambda:
                foreach (ParameterSyntax parameter in lambda.Parameters)
                {
                    Reject(parameter.Name, lambda.Span, "declare");
                }

                if (lambda.BlockBody is not null)
                {
                    Visit(lambda.BlockBody);
                }

                if (lambda.ExpressionBody is not null)
                {
                    Visit(lambda.ExpressionBody);
                }

                break;
            case AwaitExpression awaitExpression:
                Visit(awaitExpression.Operand);
                break;
            case RangeExpression range:
                if (range.Start is not null)
                {
                    Visit(range.Start);
                }

                if (range.End is not null)
                {
                    Visit(range.End);
                }

                break;
            case SwitchExpression switchExpression:
                Visit(switchExpression.Operand);
                foreach (SwitchArm arm in switchExpression.Arms)
                {
                    Visit(arm.Pattern);
                    if (arm.Guard is not null)
                    {
                        Visit(arm.Guard);
                    }

                    Visit(arm.Result);
                }

                break;
        }
    }

    private void Visit(ReplPattern pattern)
    {
        switch (pattern)
        {
            case ConstantPattern constant:
                Visit(constant.Expression);
                break;
            case TypePattern type when type.VariableName is not null:
                Reject(type.VariableName, type.Span, "declare");
                break;
        }
    }

    private void RejectTarget(
        ReplExpression expression,
        global::Jaz.Repl.Lexing.SourceSpan span,
        string action)
    {
        if (expression is IdentifierExpression identifier)
        {
            Reject(identifier.Name, span, action);
        }
    }

    private void Reject(string name, global::Jaz.Repl.Lexing.SourceSpan span, string action)
    {
        if (_protectedNames.Contains(name))
        {
            throw new ReplInputConflictException(
                $"Cannot {action} protected input '{name}' at line {span.Line}, column {span.Column}.");
        }
    }
}
