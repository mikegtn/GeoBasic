namespace GeoBasic.Core;

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        private object? InvokeApiMember(ObjectInstance instance, string name, object?[] args, SourceSpan span)
        {
            CheckAsyncCancellation();
            if (InTransaction)
                RejectTransactionEffect("API." + name, span);

            EnterRoutine(span);
            try
            {
                // Public HTTP convenience methods go through the protected virtual
                // Call method, so an ordinary subclass can customise all requests.
                object?[]? request = name.ToUpperInvariant() switch
                {
                    "REQUEST" => [args[0], args[1], args.Length >= 3 ? args[2] : null, args.Length == 4 ? args[3] : null],
                    "GET" or "DELETE" => [name.ToUpperInvariant(), args[0], null, null],
                    "POST" or "PUT" or "PATCH" => [name.ToUpperInvariant(), args[0], args[1], args.Length == 3 ? args[2] : null],
                    _ => null
                };
                object? result;
                if (request is not null)
                {
                    var target = instance.FindMember("Call", null);
                    result = Invoke((RoutineDecl)target.Declaration, instance, request, span, target.Owner);
                }
                else
                {
                    result = instance.Api!.CallMethod(name, args, span, ActiveCancellation);
                    if (result is BasicMcpServer server)
                        result = nativeLifetime.Track(server);
                }

                CheckAsyncCancellation();
                return result;
            }
            finally { routineDepth--; }
        }
    }
}
