using Xunit.Sdk;
using Xunit.v3;

//xUnit runs test classes in parallel by default. Some of what this package keeps is process-wide,
//such as the descriptor cache and the generated-reader registry, so the classes of this suite run
//one after another: a test never sees what another is adding to them at the same moment. The suite
//is short either way.
[assembly: Parallelization(Mode = ParallelMode.None)]
