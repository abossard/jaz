import * as esbuild from "esbuild";
import * as path from "node:path";

const includeTests = process.argv.includes("--tests");
const minify = process.argv.includes("--minify");

const builds = [
  esbuild.build({
    entryPoints: ["src/extension.ts"],
    bundle: true,
    platform: "node",
    format: "cjs",
    target: "node20",
    outfile: "dist/extension.js",
    external: ["vscode"],
    sourcemap: true,
    minify
  }),
  esbuild.build({
    entryPoints: ["src/webview-ui/main.ts"],
    bundle: true,
    platform: "browser",
    format: "iife",
    target: "es2022",
    outfile: "dist/webview/webview.js",
    sourcemap: true,
    minify
  }),
  esbuild.build({
    entryPoints: ["src/webview-ui/styles.css"],
    bundle: true,
    outfile: "dist/webview/webview.css",
    minify
  }),
  esbuild.build({
    entryPoints: ["src/webview-ui/inspector.ts"],
    bundle: true,
    platform: "browser",
    format: "iife",
    target: "es2022",
    outfile: "dist/webview/inspector.js",
    sourcemap: true,
    minify
  }),
  esbuild.build({
    entryPoints: ["src/webview-ui/inspector.css"],
    bundle: true,
    outfile: "dist/webview/inspector.css",
    minify
  }),
  esbuild.build({
    entryPoints: ["src/webview-ui/wireTrace.ts"],
    bundle: true,
    platform: "browser",
    format: "iife",
    target: "es2022",
    outfile: "dist/webview/wireTrace.js",
    sourcemap: true,
    minify
  }),
  esbuild.build({
    entryPoints: ["src/webview-ui/wireTrace.css"],
    bundle: true,
    outfile: "dist/webview/wireTrace.css",
    minify
  })
];

if (includeTests) {
  builds.push(
    esbuild.build({
      entryPoints: {
        "traceReducer.test": "src/test/unit/traceReducer.test.ts",
        "languageModelSelection.test": "src/test/unit/languageModelSelection.test.ts",
        "unwrapCodeFence.test": "src/test/unit/unwrapCodeFence.test.ts"
      },
      bundle: true,
      platform: "node",
      format: "cjs",
      target: "node20",
      outdir: "dist/test/unit",
      external: ["mocha"],
      sourcemap: true
    }),
    esbuild.build({
      entryPoints: ["src/test/integration/extension.test.ts"],
      bundle: true,
      platform: "node",
      format: "cjs",
      target: "node20",
      outfile: "dist/test/integration/extension.test.js",
      external: ["vscode", "mocha"],
      sourcemap: true
    })
  );
}

await Promise.all(builds);
console.log(`Built vscode-jaz bundles in ${path.resolve("dist")}${includeTests ? " (with tests)" : ""}.`);
