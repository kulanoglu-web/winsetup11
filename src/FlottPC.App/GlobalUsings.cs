// WPF-Projekte bekommen System.IO nicht automatisch (Namenskonflikt mit System.Windows.Shapes.Path).
global using System.IO;
global using Path = System.IO.Path;
