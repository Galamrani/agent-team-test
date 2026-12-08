// Adapter tests change the process environment (PATH, git identity) and run real programs: one test at a time.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
