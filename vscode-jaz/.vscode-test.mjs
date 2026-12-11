import { defineConfig } from "@vscode/test-cli";
import * as path from "node:path";

export default defineConfig({
  files: "dist/test/integration/**/*.test.js",
  workspaceFolder: path.resolve(".."),
  mocha: {
    ui: "tdd",
    timeout: 45000
  },
  launchArgs: [
    "--disable-extensions"
  ]
});
