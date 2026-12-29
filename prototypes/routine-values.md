# Routine values

Both compilers already accept a routine call as an argument. They evaluate it at the call site and check its return type against the receiving parameter. Run the prototype to compare an immediate call with a value provider evaluated by its consumer.

    geobasic run prototypes/routine-values.bas

Each line prints 14. Changing the provider to return a String fails static checking. A bare routine name still resolves as a variable in a value expression.

A deferred call can use a typed interface today, as the second example shows. First-class routine values would need an explicit way to capture a routine or method and an exact parameter and return signature. Start by binding a named routine or bound method and calling it through that signature. Define the lifetime of the receiver, the meaning of mutable captures and the existing Async and Wait restrictions before supporting closures. Return-type checking controls what value crosses the boundary. Calls can still have effects, including I/O.

## Registering MCP tools

The [HTTP sample](http/api.bas) stores a handler alongside each tool's name, description and input schema. Listing tools reads the definitions. Calling a tool selects a handler by name, checks the argument keys against its schema and supplies the arguments and verified subject. Both `greet` and `journey_minutes` implement the same contract.

```basic
Interface ToolHandler
    Function Invoke(arguments As JsonValue, subject As String) As JsonValue
End Interface
```

In registration trials both 0.50 compilers accepted the handler objects and rejected a mismatched `Invoke` signature. With an equivalent named function, passing `Greet` produced `Unknown variable 'Greet'`. Passing `Greet(JsonObject(), "test")` supplied a `JsonValue` where the registry expected a `ToolHandler`. At registration time the caller's arguments and identity are still unknown.

This gives a specific use for a typed reference to a named function. Each stateless tool could supply a function directly and share the same checked signature. The registry would still own the schema and dispatch rules. Neither tool captures local variables, so this example gives no evidence of a need for closures.
