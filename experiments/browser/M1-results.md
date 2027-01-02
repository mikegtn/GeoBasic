# Browser execution in M1

**2 January 2027 · 0.53 development build**

Both Chrome and Firefox ran the reviewed programs offline after the initial worker load. The C# compiler and the stage-one GeoBasic compiler produced byte-identical images for all five source files. The page used the reference compiler’s images.

| Check | Observed in both browsers |
| --- | --- |
| Array and Integer | Printed `9007199254740993` with no lost digit |
| Closure | Printed `15` after the outer variable changed |
| Decimal callback | Captured a threshold, filtered an array and printed `0.30` |
| Runtime fault | Reported `fault.bas:2:9 Division by zero.` |
| Damaged checksum | Rejected before execution. A fresh run of the undamaged program passed in the same worker. |
| Active loop | Received a message triggered by Print inside the loop. Manual Stop and a separate five-second timeout each terminated the worker. The next run succeeded after both. |

The [harness](smoke.py) loaded the sum in five new workers per browser. In the fifth worker, it disabled networking and ran the sum ten more times. It then ran the closure, Decimal, error, checksum and original sum cases twice each. Playwright observed no new requests in these 20 offline checks per browser. The loopback server recorded no additional file responses. Networking was restored before testing worker restarts.

## What failed initially

On the first Chrome run the closure passed, then the Decimal filter failed during initialisation of `GeoBasic.Core.HttpLibrary`. Checking whether `Filter` was a built-in reached an HTTP signature table which initialised a sockets handler. Constructing that handler in the browser failed before the callback ran. [HttpLibrary](../../src/GeoBasic.Core/HttpLibrary.cs) now creates the shared client on first use, with the same handler settings. The browser checks passed on rerun. A separate desktop loopback test issued two successful GETs from source and two from linked bytecode.

## Measurements

The test used a Windows x64 development checkout based on `ab34b1f` with the M1 changes, Intel Core Ultra 7 356H, .NET SDK 10.0.405 and no optional workloads. The [build and test commands](README.md) use the Release configuration. The timings below come from a clean output directory on the same machine as the [M0 probe](M0-results.md).

| Engine | Five new workers, ms | Median | Ten offline repeats of the sum, ms | Median |
| --- | --- | ---: | --- | ---: |
| Chrome 159.0.8154.113 | 428.6, 403.9, 394.4, 421.9, 404.1 | 404.1 | 15.2, 14.8, 14.4, 13.6, 14.9, 15.4, 13.6, 15.0, 15.6, 14.5 | 14.85 |
| Firefox 162.0.1 | 532, 606, 554, 544, 646 | 554 | 1, 1, 1, 1, 1, 1, 2, 1, 1, 1 | 1 |

Each first load served 17,414,236 uncompressed response body bytes through first output, excluding HTTP headers. Published files excluding compression variants totalled 21,292,382 bytes. On disk, Brotli copies totalled 6,153,388 bytes and gzip copies 8,016,609 bytes. We did not measure compressed transfers or peak memory. Browser scheduling and timer resolution affect click-to-output times.

There were 46 log lines containing IL warnings. The SDK also reported that SQLite native assets were not linked. No fixture attempts database access. These runs establish neither host-service compatibility nor a safe environment for untrusted code.

**Recommendation.** Continue the restricted bytecode trial. Measure the benefit of excluding desktop dependencies and compare compressed network transfers before committing to a runtime split. Keep the browser compiler, arbitrary source entry and a cold offline launch outside this result.
