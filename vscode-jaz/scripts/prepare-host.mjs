import { copyFileSync, existsSync, readdirSync, rmSync, statSync } from "node:fs";
import path from "node:path";
import { spawnSync } from "node:child_process";
import { fileURLToPath } from "node:url";

const extensionRoot = path.resolve(fileURLToPath(new URL("..", import.meta.url)));
const repositoryRoot = path.dirname(extensionRoot);
const hostRoot = path.join(extensionRoot, "bin", "host");

rmSync(hostRoot, { recursive: true, force: true });

const publish = spawnSync(
  "dotnet",
  [
    "publish",
    path.join(repositoryRoot, "src", "Jaz.Cli", "Jaz.Cli.csproj"),
    "-c",
    "Release",
    "-p:PublishAot=false",
    "-p:SelfContained=false",
    "-o",
    hostRoot
  ],
  {
    cwd: extensionRoot,
    stdio: "inherit"
  }
);

if (publish.error) {
  throw publish.error;
}
if (publish.status !== 0) {
  process.exit(publish.status ?? 1);
}

rmSync(path.join(hostRoot, "runtimes"), { recursive: true, force: true });
rmSync(path.join(hostRoot, "jaz"), { force: true });
rmSync(path.join(hostRoot, "jaz.exe"), { force: true });
// The VS Code backend uses the reverse bridge, so omit the optional 26 MB SDK wrapper.
rmSync(path.join(hostRoot, "Microsoft.Copilot.SDK.dll"), { force: true });
removePdbFiles(hostRoot);

const hostAssembly = path.join(hostRoot, "jaz.dll");
if (!existsSync(hostAssembly) || !statSync(hostAssembly).isFile()) {
  throw new Error(`Managed JAZ host publish did not create ${hostAssembly}.`);
}

copyFileSync(
  path.join(repositoryRoot, "LICENSE"),
  path.join(extensionRoot, "LICENSE")
);

function removePdbFiles(directory) {
  for (const entry of readdirSync(directory, { withFileTypes: true })) {
    const entryPath = path.join(directory, entry.name);
    if (entry.isDirectory()) {
      removePdbFiles(entryPath);
    } else if (entry.isFile() && entry.name.endsWith(".pdb")) {
      rmSync(entryPath);
    }
  }
}
