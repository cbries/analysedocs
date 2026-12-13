# Third-party notices

Dependencies are distributed under their own licenses. The project includes jQuery; its license is
in [Web/wwwroot/lib/jquery/LICENSE.txt](Web/wwwroot/lib/jquery/LICENSE.txt). The frontend build
uses Font Awesome, PDF.js and Tailwind CSS; their dependency metadata is in
[Web/package-lock.json](Web/package-lock.json), and Font Awesome and PDF.js license files are
copied into the generated assets. The web application uses MetadataExtractor via NuGet.

Docker images additionally include operating-system packages such as Poppler, Tesseract,
LibreOffice, GVFS and FFmpeg. Consult the corresponding package distributions for license terms.
Ollama and downloaded models are separate dependencies and may have their own license conditions.
