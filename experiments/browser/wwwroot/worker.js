import { dotnet } from "./_framework/dotnet.js";

function fail(error) {
    self.postMessage({ kind: "error", text: String(error).slice(0, 4096) });
}

try {
    const { getAssemblyExports, getConfig, setModuleImports } = await dotnet.create();
    setModuleImports("probe", { started: () => self.postMessage({ kind: "started" }) });
    const { Program } = await getAssemblyExports(getConfig().mainAssemblyName);
    self.onmessage = event => {
        if (event.data.kind !== "run") return;
        try {
            self.postMessage({ kind: "output", text: Program.Run(event.data.fixture) });
        } catch (error) {
            fail(error);
        }
    };
    self.postMessage({ kind: "ready" });
} catch (error) {
    fail(error);
}
