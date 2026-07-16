/**
 * EZCode 扩展打包脚本。
 * 用 esbuild 把扩展及其 workspace 依赖（@ezcode/*）打包成单个 CJS 文件。
 * vscode 模块由宿主提供，必须 external。
 */
import esbuild from "esbuild";

const production = process.argv.includes("--production");
const watch = process.argv.includes("--watch");

/** @type {import('esbuild').BuildOptions} */
const options = {
  entryPoints: ["src/extension.ts"],
  bundle: true,
  outfile: "dist/extension.js",
  platform: "node",
  format: "cjs",
  target: "node18",
  // vscode 由宿主在运行时注入，不能打包。
  external: ["vscode"],
  sourcemap: !production,
  minify: production,
  logLevel: "info",
};

if (watch) {
  const ctx = await esbuild.context(options);
  await ctx.watch();
  console.log("[esbuild] 监听中…");
} else {
  await esbuild.build(options);
  console.log("[esbuild] 构建完成");
}
