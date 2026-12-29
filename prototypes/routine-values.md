# Named functions and closures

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

The [HTTP sample](../examples/http-api.bas) shares a greeting handler between an HTTP route and an MCP tool. The [packaged HttpApi module](../src/GeoBasic.Cli/modules/HttpApi.bas) defines the signature as `Delegate Function Handler(input As JsonValue, subject As String) As JsonValue`.

```basic
Dim app = New HttpApi.Router()
Dim greetingHandler = MakeGreeting(Environment("GEOBASIC_HTTP_GREETING", "Hello"))
app.MapProtected("POST", "/v1/greeting", "greeting:write", greetingHandler)
app.Tool("greet", greetingHelp, greeting, greetingHandler)
app.Tool("journey_minutes", journeyHelp, journey, AddressOf JourneyMinutes As HttpApi.Handler)
```

The router stores each description alongside its handler. Listing tools exposes only metadata. On a call, the host validates the caller's token and checks the arguments against the [registered input schema](../docs/http-server.md#tool-input-schemas). The router invokes the registered function with the arguments and the verified subject. Each route can require its own scope.

Changing the unused `subject` parameter of `JourneyMinutes` from String to Integer makes both compilers reject its registration with `Function 'JourneyMinutes' does not match delegate signature 'HttpApi.Handler'.` The error points to the binding even though the function body still type-checks.

Both compilers generate a stateless forwarding class for each function and signature pair in a source unit. This preserves the existing call checks and object semantics. It still costs an allocation when a reference is created and an extra method call when it runs.

## What the closure adds

`JourneyMinutes` needs only the values supplied when the tool runs. The greeting also depends on a setting chosen when the router is built. `MakeGreeting` returns a function which retains that setting after the call has finished.

```basic
Return Function(arguments, subject) Captures(salutation As String) As HttpApi.Handler
```

The closure stores the salutation. The router supplies the arguments and the verified subject when it calls `Invoke`. The [independent client test](../tests/http/mcp_smoke.py) sets the salutation to `Croeso` and checks both the HTTP response and the MCP result. Each call still receives its own authenticated subject.

The [fare example](../examples/closures.bas) shows why the copy matters. Two calls to the same factory return independent calculators. Calling them in either order preserves the adult and child rates. Both compilers generate one class per expression, with private fields for the copies and a constructor that initialises them. See the [capture rules](../docs/language-specification.md#closures).

The copies live as long as the closure. A [served application](../docs/http-server.md#workers-and-request-isolation) creates a new router and closures for each operation, even when the same worker process handles successive requests. A counter shared across requests still needs separate storage. Shared writable locals, captured objects and bound instance methods would each need additional rules for lifetime and mutation.
