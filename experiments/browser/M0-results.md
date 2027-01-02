# First browser run • 2 January 2027

The [fixed array sum](probe.bas) ran in the existing bytecode VM in both browsers. The correct result was `9007199254740993` followed by a newline. Ten repeat executions per browser passed after the context went offline. The page observed no new requests on these repeats. A separate stop during worker startup followed by a new run succeeded in each browser.

**Recommendation.** Continue the restricted VM experiment. Packaging the complete Core worked for this case. Check more instructions, error handling and the costs of host dependencies before separating the runtime. This is evidence for desktop-compiled bytecode, with no compiler in the page.

## Conditions

* Probe sources from [01e8beb](https://github.com/mikegtn/GeoBasic/commit/01e8bebd2c854ea7c619bfefcbcae79a7c6aadb6), Core and compilers from the 0.52.0 checkout at 2e25c87. Built in a clean experiment directory with copies of Core sources and embedded resources. The reference compiler and bootstrapped GeoBasic command produced byte-identical probe files. The exact file used by the worker also passed the desktop run.
* Windows x64 build 26300, Intel Core Ultra 7 356H, .NET SDK 10.0.405, no optional workloads installed. Release publish via the WebAssembly SDK. Playwright 1.66.1, headless Chrome channel and Playwright Firefox.
* The loopback HTTP server disabled caching and served files without transfer compression. Published files excluding .br and .gz totalled 21,253,459 bytes. The .br files totalled 6,147,007 bytes and .gz files 8,008,849 bytes. These are file sizes, not bytes transferred. Actual network byte counts and peak memory were not measured.
* There were 46 log lines containing IL warnings, including trimming warnings for JSON serialisation, SQL client and configuration code. No error appeared in the timed browser runs. Success here does not clear warnings for other fixtures.

## Click to output, milliseconds

| Engine | Five new workers | Median | Ten offline repeats in the fifth worker | Median | After Stop |
| --- | --- | ---: | --- | ---: | ---: |
| Chrome 159.0.8154.113 | 447.3, 446.3, 406.1, 394.4, 406.7 | 406.7 | 13.7, 14.7, 15.1, 15.9, 15.6, 15.2, 14.3, 15.1, 14.7, 15.3 | 15.1 | 402.5 |
| Firefox 162.0.1 | 577, 545, 525, 563, 556 | 556 | 2, 1, 1, 2, 2, 1, 1, 1, 1, 1 | 1 | 548 |

New workers include VM setup and verification within one browser session. Repeat timing includes worker messaging and page scheduling. Timer resolution varies. These figures describe this run only.

## Reproduce

Follow the [publish instructions](README.md) first. Use Python with Playwright, an installed Chrome channel and the matching Playwright Firefox binary. Run from the repository root.

```sh
python experiments/browser/smoke.py experiments/browser/bin/Release/net10.0/publish/wwwroot chrome firefox
```

The harness serves only the supplied publish folder on loopback. It tests the browser's offline setting after load. It does not test a cold offline page load, interrupting a running loop, hostile bytecode or arbitrary user input. Next run the closure, error and cancellation fixtures specified in the plan and capture network and memory measurements.
