# Child process progress

Run from the repository root with GeoBasic 0.48 or later. Supply the path to the GeoBasic executable itself, then the worker program. The parent launches the executable directly.

```powershell
$runtime = 'C:\path\to\geobasic.exe'
& $runtime run examples/child-progress/parent.bas $runtime examples/child-progress/worker.bas
```

On Linux, use the full path to the native command:

```sh
/path/to/geobasic run examples/child-progress/parent.bas /path/to/geobasic examples/child-progress/worker.bas
```

Both BASIC files can also be compiled to `.blc` and run the same way.

```text
1 Starting the work
2 Reading the sample
3 Finishing the work
Worker confirmed receipt before exit.
```

The worker writes each JSON message to a temporary file and renames it in the same directory to publish it. `Watch` delivers file changes while `Async(RunProgram(...))` is in flight. The parent buffers out-of-order messages and prints each sequence once. In this fixture the worker waits for receipts after sequences 2 and 3, so all three progress lines reach the parent while the worker is alive.

The fixture allows three distinct sequence numbers and limits each frame to 1 KiB and puts both directories under one newly created temporary folder. Deadlines bound the watches and the process, and `Finally` deletes the folder after the coordinator completes or reports a failure. The parent expects a trusted worker in the same user account.

A native pipe interface would carry the frames without creating files and would need its own output queues, framing, cancellation and close rules. Here standard output and error still belong to `ProgramResult` and are available when the child exits.
