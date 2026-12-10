# Espacio en disco

App de escritorio para Windows y Mac que analiza un disco o una carpeta y muestra de forma visual qué ocupa cada cosa, para poder liberar espacio.

## Funciones

- **Consejos**: clasifica lo que ocupa espacio en verde (se puede borrar: carpetas de compilación, instaladores ya usados, RAR/ZIP ya extraídos…), naranja (revisa antes: archivos grandes sin tocar desde hace meses, comprimidos e ISO antiguos, descargas viejas, posibles duplicados, carpetas olvidadas) y rojo (no lo borres a mano: juegos, programas, emuladores, archivos de Windows, con cómo quitarlos bien). Al seleccionar cualquier cosa aparece su recomendación. Botones para borrar de una vez todo lo verde (o también lo naranja), y casilla de «revisado» en lo naranja para pasarlo a verde; las marcas se guardan entre sesiones.
- **Anillos (sunburst)**: el centro es la carpeta actual y cada anillo es un nivel más hacia dentro. Clic para entrar, clic en el centro para subir.
- **Bloques (treemap)**: rectángulos proporcionales al tamaño, con dos niveles.
- **Más grandes**: los 300 archivos que más ocupan.
- **Por tipo**: gráfico circular por categoría (vídeo, imágenes, código…) y los archivos más grandes de cada una.
- **Limpieza**: papelera, temporales, caché de Windows Update, cachés de navegadores y de desarrollo (Gradle, npm, NuGet, pip), hibernación. En Mac: papelera, cachés de apps, registros, Xcode, cachés de desarrollo, copias de iPhone y Descargas.
- **Borrar** con clic derecho: a la papelera o definitivamente, siempre con confirmación. Las carpetas del sistema (Windows, /System, la Librería…) están protegidas.
- Escaneo en paralelo: un disco con ~4 millones de archivos tarda unos 40 s.

## Descargar

En [Releases](../../releases):

- **Windows 10/11 x64**: `EspacioDisco.exe`. No necesita instalar nada.
- **Mac con Intel**: `EspacioDisco-Mac-Intel.zip`. **Mac con Apple Silicon (M1…)**: `EspacioDisco-Mac-AppleSilicon.zip`. No necesitan instalar nada; macOS 12 o posterior.

### Abrir en Mac la primera vez

La app no está firmada por Apple, así que macOS la bloquea al principio:

1. Descomprime el zip y arrastra «Espacio en disco» a Aplicaciones.
2. Ábrela con doble clic; si dice que no se puede abrir, ve a **Ajustes del Sistema → Privacidad y seguridad** y pulsa **«Abrir igualmente»** (en macOS antiguos vale con clic derecho → Abrir).
3. Para que pueda ver todo el disco, pulsa «Dar acceso total al disco» dentro de la app y activa «Espacio en disco» en esa lista. Luego ciérrala y vuelve a abrirla.

## Compilar

```powershell
dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publicado
```

En Windows, para ver carpetas protegidas y usar las limpiezas del sistema, pulsa «Reiniciar como administrador» dentro de la app. El `.app` de Mac lo monta el flujo `.github/workflows/mac.yml` al publicar una versión.
