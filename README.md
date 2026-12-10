# Espacio en disco

App de escritorio para Windows que analiza un disco o una carpeta y muestra de forma visual qué ocupa cada cosa, para poder liberar espacio.

## Funciones

- **Consejos**: clasifica lo que ocupa espacio en verde (se puede borrar: carpetas de compilación, instaladores ya usados, RAR/ZIP ya extraídos…), naranja (revisa antes: archivos grandes sin tocar desde hace meses, comprimidos e ISO antiguos, descargas viejas, posibles duplicados, carpetas olvidadas) y rojo (no lo borres a mano: juegos, programas, emuladores, archivos de Windows, con cómo quitarlos bien). Al seleccionar cualquier cosa aparece su recomendación. Botones para borrar de una vez todo lo verde (o también lo naranja), y casilla de «revisado» en lo naranja para pasarlo a verde; las marcas se guardan entre sesiones.
- **Anillos (sunburst)**: el centro es la carpeta actual y cada anillo es un nivel más hacia dentro. Clic para entrar, clic en el centro para subir.
- **Bloques (treemap)**: rectángulos proporcionales al tamaño, con dos niveles.
- **Más grandes**: los 300 archivos que más ocupan.
- **Por tipo**: gráfico circular por categoría (vídeo, imágenes, código…) y los archivos más grandes de cada una.
- **Limpieza**: papelera, temporales, caché de Windows Update, cachés de navegadores y de desarrollo (Gradle, npm, NuGet, pip), hibernación.
- **Borrar** con clic derecho: a la papelera o definitivamente, siempre con confirmación. Las carpetas de Windows y de sistema están protegidas.
- Escaneo en paralelo: un disco con ~4 millones de archivos tarda unos 40 s.

## Requisitos

- Windows 10/11 x64
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)

## Compilar

```powershell
dotnet publish -c Release -p:PublishSingleFile=true -o publicado
```

El ejecutable queda en `publicado\EspacioDisco.exe`. Para ver carpetas protegidas y usar las limpiezas del sistema, pulsa «Reiniciar como administrador» dentro de la app.
