# Typed references to named functions

The [example](routine-values.bas) compares an immediate call with a function passed to its consumer. Run it with a 0.51 development build.

    geobasic run prototypes/routine-values.bas

Both lines print 14. In the first, `PlatformCount()` supplies an Integer before `WithSpare` runs. In the second, `ReadAndAddSpare` decides when to call `source.Invoke()`.

```basic
Delegate Function IntegerSource() As Integer
Dim deferred = AddressOf PlatformCount As IntegerSource
Print ReadAndAddSpare(deferred)
```

Changing the declared result of `PlatformCount` to String makes the binding fail at compile time. A bare name still denotes a variable or constant. The [language specification](../docs/language-specification.md#named-function-references) covers signature matching and module imports.

## Registering MCP tools

The [HTTP sample](http/api.bas) builds the same registry for listings and calls. A listing needs each tool's schema and description, while a call also needs its implementation. The original sample used a separate class for each tool with a single `Invoke` method. Both registrations now name the function directly.

```basic
Delegate Function ToolHandler(arguments As JsonValue, subject As String) As JsonValue

tools.Add(New RegisteredTool("greet", greetingHelp, greeting, AddressOf Greet As ToolHandler))
tools.Add(New RegisteredTool("journey_minutes", journeyHelp, journey, AddressOf JourneyMinutes As ToolHandler))
```

Listing tools reads the descriptions and schemas without running either function. On a call, `RegisteredTool.CallTool` checks the supplied keys, then calls `Me.handler.Invoke(arguments, subject)`. The host still supplies the verified subject separately. The HTTP greeting route calls the same `Greet` function directly.

Changing the unused `subject` parameter of `JourneyMinutes` from String to Integer makes both compilers reject its registration with `Function 'JourneyMinutes' does not match delegate signature 'ToolHandler'.` The error points to the binding even though the function body still type-checks.

Both compilers generate a stateless forwarding class for each function and signature pair in a source unit. This preserves the existing call checks and object semantics. It still costs an allocation when a reference is created and an extra method call when it runs.

## Closure scope for a later version

Neither MCP tool needs to retain a local variable. A useful test for a future closure would be a factory that returns a fare calculator with its own discount rate. Create two calculators, let the factory return, then call them in either order. Each should retain its own rate.

The smallest experiment would keep the declared delegate signature and allow a function body to retain explicitly selected, read-only values. Before choosing syntax, settle these questions.

- **Lifetime.** What keeps a captured value alive after the defining call returns, and when can the runtime release it? A bound instance method would also retain its receiver. Treat receiver binding as a separate decision.
- **Mutation.** Copying a record and copying an object reference have different effects in GeoBasic. Decide what should happen when a caller reassigns a variable, mutates a referenced object or creates several functions in a loop. Shared writable variables would need their own rules.
- **Execution.** Define how captured state behaves on transaction rollback, across asynchronous workers and after a `Wait` timeout. Check that the debugger can show retained state and that both compilers can verify the same module after the original source has gone.

The 0.51 implementation stops at named functions. Lambda bodies, nested functions, bound methods and captured environments remain outside this change.
