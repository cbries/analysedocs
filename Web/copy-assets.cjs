const fs = require("node:fs");
const path = require("node:path");

const source = path.join(__dirname, "node_modules", "@fortawesome", "fontawesome-free");
const destination = path.join(__dirname, "wwwroot", "lib", "fontawesome");
fs.mkdirSync(destination, { recursive: true });
for (const name of ["css", "webfonts"]) {
  fs.cpSync(path.join(source, name), path.join(destination, name), { recursive: true });
}
fs.copyFileSync(path.join(source, "LICENSE.txt"), path.join(destination, "LICENSE.txt"));

const pdfSource = path.join(__dirname, "node_modules", "pdfjs-dist");
const pdfDestination = path.join(__dirname, "wwwroot", "lib", "pdfjs");
fs.mkdirSync(path.join(pdfDestination, "build"), { recursive: true });
for (const name of ["pdf.mjs", "pdf.worker.mjs"]) {
  fs.copyFileSync(path.join(pdfSource, "build", name), path.join(pdfDestination, "build", name));
}
for (const name of ["cmaps", "standard_fonts", "wasm", "iccs"]) {
  fs.cpSync(path.join(pdfSource, name), path.join(pdfDestination, name), { recursive: true });
}
fs.copyFileSync(path.join(pdfSource, "LICENSE"), path.join(pdfDestination, "LICENSE"));
