string path = @"C:\Yash\STUFF\NuGetDependencyReviewer\SampleProject\SampleProject.csproj";
var scanner = new NuGetDependencyScanner(path);
await scanner.PrintDependencies();