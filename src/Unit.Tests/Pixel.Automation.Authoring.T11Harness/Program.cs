using Pixel.Automation.Authoring;

if (args.Length != 4) throw new ArgumentException("Pass the checked-in AutomationSpec, new project destination, PixelHome, and application inventory.");
var spec = SpecJson.Read<AutomationSpec>(args[0]);
var context = AuthoringContext.Discover(args[2], args[3]);
var report = new ProjectExporter().Export(spec, context, args[1]);
if (!report.Success) throw new InvalidOperationException(string.Join(Environment.NewLine, report.Diagnostics));
Console.WriteLine(report.ProjectFile);
