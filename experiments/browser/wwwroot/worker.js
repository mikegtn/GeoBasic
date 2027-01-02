import { dotnet } from "./_framework/dotnet.js";

function fail(error) {
    self.postMessage({ kind: "error", text: String(error).slice(0, 4096) });
}

try {
    const { getAssemblyExports, getConfig } = await dotnet.create();
    const { Program } = await getAssemblyExports(getConfig().mainAssemblyName);
    self.onmessage = event => {
        if (event.data !== "run") return;
        try {
            self.postMessage({ kind: "output", text: Program.Run() });
        } catch (error) {
            fail(error);
        }
    };
    self.postMessage({ kind: "ready" });
} catch (error) {
    fail(error);
}
