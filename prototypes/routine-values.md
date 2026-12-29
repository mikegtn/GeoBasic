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

The [HTTP sample](../examples/http-api.bas) shares a single reference to `Greet` between an HTTP route and an MCP tool. The [packaged HttpApi module](../src/GeoBasic.Cli/modules/HttpApi.bas) defines the signature as `Delegate Function Handler(input As JsonValue, subject As String) As JsonValue`.

```basic
Dim app = New HttpApi.Router()
Dim greetingHandler = AddressOf Greet As HttpApi.Handler
app.MapProtected("POST", "/v1/greeting", "greeting:write", greetingHandler)
app.Tool("greet", greetingHelp, greeting, greetingHandler)
app.Tool("journey_minutes", journeyHelp, journey, AddressOf JourneyMinutes As HttpApi.Handler)
```

The router stores each description alongside its handler. Listing tools reads only the descriptions and schemas. On a call, the router checks the argument names and invokes the registered function with the arguments and the verified subject. Each route can require its own scope. The host checks the caller's token before the function runs.

Changing the unused `subject` parameter of `JourneyMinutes` from String to Integer makes both compilers reject its registration with `Function 'JourneyMinutes' does not match delegate signature 'HttpApi.Handler'.` The error points to the binding even though the function body still type-checks.

Both compilers generate a stateless forwarding class for each function and signature pair in a source unit. This preserves the existing call checks and object semantics. It still costs an allocation when a reference is created and an extra method call when it runs.

## Closure scope for a later version

Neither MCP tool needs to retain a local variable. A closure would help if a factory needed to return several handlers with the same code and different settings. For example, two fare calculators could retain different discounts after the factory returns. A [served application](../docs/http-server.md#host-and-program-contract) builds its router in a fresh process for each operation. Any captured setting would last only for that process. A counter shared across requests needs separate storage.

The first experiment should keep the existing delegate signature and `.Invoke`. Start with explicitly selected, read-only copies of scalar locals and parameters. Both compilers already generate a class for a function reference. They could add constructor arguments and private fields to that class, then compile the function body against those fields. This would let us test the idea with existing objects and bytecode. No syntax has been chosen.

The first acceptance test would return two calculators, change the original rate and call the calculators in either order. Each must retain its original rate. A loop must capture the value for each iteration. Both compilers must reject writes to captured values and produce interchangeable compiled modules which work without their sources.

Further decisions would widen the scope.

- **Lifetime.** What keeps a captured value alive after the defining call returns, and when can the runtime release it? A bound instance method would also retain its receiver. Treat receiver binding as a separate decision.
- **Mutation.** Copying a record and copying an object reference have different effects in GeoBasic. Decide what should happen when a caller reassigns a variable, mutates a referenced object or creates several functions in a loop. Shared writable variables would need their own rules.
- **Execution.** Define how captured state behaves on transaction rollback, across asynchronous workers and after a `Wait` timeout. Check that the debugger can show retained state and that both compilers can verify the same module after the original source has gone.

The 0.51 implementation stops at named functions. Lambda bodies, nested functions, bound methods and captured environments remain outside this change.
