using System.Runtime.CompilerServices;

namespace GeoBasic.Core;

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        private sealed class ExceptionState(BasicException error)
        {
            public BasicErrorValue Value { get; } = new(error.Message, error.Span);
            public bool Notified { get; set; }
        }

        private readonly ConditionalWeakTable<BasicException, ExceptionState> exceptionStates = new();
        private readonly Stack<BasicException> caughtExceptions = new();
        private int activeExceptionHandlers;

        private ExceptionState State(BasicException error) =>
            exceptionStates.GetValue(error, static exception => new ExceptionState(exception));

        private BasicErrorValue ExceptionValue(BasicException error) => State(error).Value;

        private static BasicException CreateThrownException(object? value, SourceSpan span) => value switch
        {
            string message => new BasicException(span, message),
            BasicErrorValue error => new BasicException(span, error.Message),
            null => new BasicException(span, "Cannot throw Nothing."),
            _ => throw new InvalidOperationException("Unresolved exception value.")
        };

        private BasicException CreateRethrow(BasicException caught)
        {
            // A bare Throw propagates the original language exception and its origin,
            // but reports a new exception event at the rethrow statement.
            State(caught).Notified = false;
            return caught;
        }

        private void EnterExceptionHandler() => activeExceptionHandlers++;
        private void LeaveExceptionHandler() => activeExceptionHandlers--;

        private void NotifyException(BasicException error, SourceSpan location, Scope scope)
        {
            if (debugger is null)
                return;
            var state = State(error);
            if (state.Notified)
                return;
            state.Notified = true;

            var frame = debugFrames!.Peek();
            frame.Location = location;
            frame.Scope = scope;
            debugger.OnException(error, location, debugFrames.Count,
                activeExceptionHandlers > 0, GetDebugFrames);
        }

        private LoopSignal ExecuteTry(TryStmt handling, Scope scope)
        {
            bool cancelled = false;
            try
            {
                var tryScope = new Scope(scope);
                if (handling.Catch is { } catcher)
                {
                    var signal = LoopSignal.None;
                    BasicException? caught = null;
                    EnterExceptionHandler();
                    try
                    {
                        signal = ExecuteBlock(handling.Body, tryScope);
                    }
                    catch (BasicException error)
                    {
                        caught = error;
                    }
                    finally
                    {
                        LeaveExceptionHandler();
                    }

                    return caught is null ? signal : ExecuteCatch(catcher, caught, scope);
                }
                return ExecuteBlock(handling.Body, tryScope);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                throw;
            }
            finally
            {
                if (!cancelled && handling.Finally is { } finalizer)
                {
                    var finallyScope = new Scope(scope);
                    DebugPoint(finalizer.Span, finallyScope);
                    AsyncStatementBoundary();
                    ExecuteBlock(finalizer.Body, finallyScope);
                }
            }
        }

        private LoopSignal ExecuteCatch(CatchClause catcher, BasicException error, Scope scope)
        {
            var catchScope = new Scope(scope);
            if (catcher.Variable is { } variable)
                catchScope.Declare(variable, "Exception", ExceptionValue(error));
            caughtExceptions.Push(error);
            try
            {
                DebugPoint(catcher.Span, catchScope);
                AsyncStatementBoundary();
                return ExecuteBlock(catcher.Body, catchScope);
            }
            finally
            {
                caughtExceptions.Pop();
            }
        }
    }
}
