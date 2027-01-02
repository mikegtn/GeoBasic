import { dotnet } from "./_framework/dotnet.js";

function fail(error) {
    self.postMessage({ kind: "error", text: String(error).slice(0, 4096) });
}

try {
    const { getAssemblyExports, getConfig, setModuleImports } = await dotnet.create();
    setModuleImports("probe", { started: () => self.postMessage({ kind: "started" }) });
    const { Program } = await getAssemblyExports(getConfig().mainAssemblyName);
    self.onmessage = event => {
        const message = event.data;
        try {
            if (message?.kind === "run") {
                self.postMessage({ kind: "output", text: Program.Run(message.fixture) });
            } else if (message?.kind === "review") {
                const { revision, control, index, x = -1, y = -1 } = message;
                if (!Number.isInteger(revision) || revision < 0 || revision > 2147483647 ||
                    !Number.isInteger(index) || index < -1 || index > 2147483647 ||
                    !Number.isInteger(x) || x < -1 || x > 2147483647 ||
                    !Number.isInteger(y) || y < -1 || y > 2147483647 ||
                    typeof control !== "string" || control.length > 128)
                    throw new Error("Invalid review event.");
                self.postMessage(JSON.parse(Program.Review(revision, control, index, x, y)));
            } else {
                throw new Error("Unknown worker message.");
            }
        } catch (error) {
            fail(error);
        }
    };
    self.postMessage({ kind: "ready" });
} catch (error) {
    fail(error);
}
