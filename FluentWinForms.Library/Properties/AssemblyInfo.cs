using System.Runtime.CompilerServices;

// El proyecto de tests valida internals del motor (pacing, tinte, caches del
// nodo) sin exponerlos en la API pública.
[assembly: InternalsVisibleTo("FluentWinForms.Tests")]
