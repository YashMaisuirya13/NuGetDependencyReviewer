string path = @"C:\Yash\STUFF\Repos\NuGetDependencyReviewer\SampleProject\SampleProject.csproj";
var scanner = new NuGetDependencyScanner(path);

// Review the dependencies
var reviewResult = await scanner.ReviewAsync();

// Print the results
scanner.PrintReport(reviewResult);