namespace GeoBasic.Core;

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        private static DatabaseExpression CreateDatabaseExpression(object? value, SourceSpan span) => value switch
        {
            string column => DatabaseExpression.Column(column),
            DatabaseValue literal => DatabaseExpression.Value(literal),
            DatabaseQuery query => DatabaseExpression.Scalar(query),
            _ => throw new BasicException(span, "DBExpr requires a column name, DBValue or DBQuery.")
        };

        private static DatabaseExpression RequireDatabaseExpression(object? value, SourceSpan span) =>
            value as DatabaseExpression ?? throw new BasicException(span, "A database expression cannot be Nothing.");

        private static DatabaseExpression DatabaseExpressionOperand(object? value, SourceSpan span) =>
            value is DatabaseValue literal ? DatabaseExpression.Value(literal) : RequireDatabaseExpression(value, span);

        private static IReadOnlyList<DatabaseValue> DatabaseExpressionValues(object? value, SourceSpan span)
        {
            if (value is not BasicArray array || array.ElementType != DatabaseBindings.ValueType)
                throw new BasicException(span, "A database membership list must be a DBValue[] array.");
            return array.Values.Select(item => item as DatabaseValue ??
                throw new BasicException(span, "Use New DBValue(Nothing) for NULL in a database membership list.")).ToArray();
        }

        private static DatabaseExpression CallDatabaseExpressionMethod(DatabaseExpression expression, string name,
            object?[] args, SourceSpan span)
        {
            try
            {
                return name.ToUpperInvariant() switch
                {
                    "COMPARE" => expression.Compare((string)args[0]!, DatabaseExpressionOperand(args[1], span)),
                    "AND" => expression.And(RequireDatabaseExpression(args[0], span)),
                    "OR" => expression.Or(RequireDatabaseExpression(args[0], span)),
                    "NOT" => expression.Not(),
                    "ISNULL" => expression.IsNull(),
                    "ISNOTNULL" => expression.IsNotNull(),
                    "IN" when args[0] is DatabaseQuery query => expression.In(query),
                    "IN" => expression.In(DatabaseExpressionValues(args[0], span)),
                    "NOTIN" when args[0] is DatabaseQuery query => expression.NotIn(query),
                    "NOTIN" => expression.NotIn(DatabaseExpressionValues(args[0], span)),
                    "BETWEEN" => expression.Between(DatabaseExpressionOperand(args[0], span), DatabaseExpressionOperand(args[1], span)),
                    "AGGREGATE" => expression.Aggregate((string)args[0]!, args.Length == 2 && (bool)args[1]!),
                    "EXISTS" => expression.Exists(),
                    "OUTER" => expression.Outer(),
                    _ => throw new BasicException(span, $"Unknown DBExpr method '{name}'.")
                };
            }
            catch (Exception error) when (error is not BasicException and not OperationCanceledException)
            {
                throw new BasicException(span, error.Message);
            }
        }
    }
}
