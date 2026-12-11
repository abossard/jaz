namespace Jaz;

public abstract class JazException : Exception
{
    protected JazException(string? message)
        : base(message)
    {
    }

    protected JazException(string? message, Exception? innerException)
        : base(message, innerException)
    {
    }
}

public class FatalException : JazException
{
    public FatalException(string? message)
        : base(message)
    {
    }

    public FatalException(string? message, Exception? innerException)
        : base(message, innerException)
    {
    }
}

public static class JazExceptions
{
    public static bool IsFatal(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (exception is FatalException or OperationCanceledException)
        {
            return true;
        }

        if (exception is AggregateException aggregate)
        {
            return aggregate.Flatten().InnerExceptions.Any(IsFatal);
        }

        return exception.InnerException is not null && IsFatal(exception.InnerException);
    }
}

public class BudgetExhaustedException : JazException
{
    public BudgetExhaustedException(string? message)
        : base(message)
    {
    }
}

public sealed class IterationLimitExhaustedException : BudgetExhaustedException
{
    public IterationLimitExhaustedException(string? message)
        : base(message)
    {
    }
}

public sealed class BudgetPoolExhaustedException : BudgetExhaustedException
{
    public BudgetPoolExhaustedException(string? message)
        : base(message)
    {
    }
}

public sealed class ReturnTypeException : JazException
{
    public ReturnTypeException(string? message)
        : base(message)
    {
    }
}

public sealed class RecursionLimitException : JazException
{
    public RecursionLimitException(string? message)
        : base(message)
    {
    }
}

public sealed class InputRenderException : JazException
{
    public InputRenderException(string? message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

public sealed class BudgetForcingException : JazException
{
    public BudgetForcingException(string? message)
        : base(message)
    {
    }
}

public sealed class FileAccessDeniedException : JazException
{
    public FileAccessDeniedException(string? message)
        : base(message)
    {
    }
}

public sealed class ReplInputConflictException : JazException
{
    public ReplInputConflictException(string? message)
        : base(message)
    {
    }
}

public sealed class ReplTimeoutPragmaException : JazException
{
    public ReplTimeoutPragmaException(string? message)
        : base(message)
    {
    }
}

public sealed class KeyEditDeniedException : JazException
{
    public KeyEditDeniedException(string? message)
        : base(message)
    {
    }
}

public sealed class InvalidEffectException : JazException
{
    public InvalidEffectException(string? message)
        : base(message)
    {
    }
}

public sealed class LlmResponseConflictException : JazException
{
    public LlmResponseConflictException(string? message)
        : base(message)
    {
    }
}

public sealed class ReturnValueConflictException : JazException
{
    public ReturnValueConflictException(string? message)
        : base(message)
    {
    }
}

public sealed class BlackboardSeedConflictException : JazException
{
    public BlackboardSeedConflictException(string? message)
        : base(message)
    {
    }
}

public sealed class BlackboardWriteConflictException : JazException
{
    public BlackboardWriteConflictException(string? message)
        : base(message)
    {
    }
}

public sealed class HookActivationException : JazException
{
    public HookActivationException(string? message)
        : base(message)
    {
    }
}

public sealed class ModelPricingUnavailableException : JazException
{
    public ModelPricingUnavailableException(string? message)
        : base(message)
    {
    }
}

public sealed class ConfigOverrideActivationException : JazException
{
    public ConfigOverrideActivationException(string? message)
        : base(message)
    {
    }
}

public sealed class CodeEditOffsetException : JazException
{
    public CodeEditOffsetException(string? message)
        : base(message)
    {
    }
}

public sealed class MessageEditIndexException : JazException
{
    public MessageEditIndexException(string? message)
        : base(message)
    {
    }
}

public sealed class MissingDropTargetException : JazException
{
    public MissingDropTargetException(string? message)
        : base(message)
    {
    }
}
