# Routine values

Both compilers already accept a routine call as an argument. They evaluate it at the call site and check its return type against the receiving parameter. Run the prototype to compare an immediate call with a value provider evaluated by its consumer.

    geobasic run prototypes/routine-values.bas

Each line prints 14. Changing the provider to return a String fails static checking. A bare routine name still resolves as a variable in a value expression.

A deferred call can use a typed interface today, as the second example shows. First-class routine values would need an explicit way to capture a routine or method and an exact parameter and return signature. Start by binding a named routine or bound method and calling it through that signature. Define the lifetime of the receiver, the meaning of mutable captures and the existing Async and Wait restrictions before supporting closures. Return-type checking controls what value crosses the boundary. Calls can still have effects, including I/O.
