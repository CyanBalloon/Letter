namespace Letter;

internal static class Program
{
    static async Task<int> Main(string[] args)
    {
        try
        {
            if (args is ["--read-only"]) return await Probe.Run(false);
            if (args is ["--read-video"]) return await Probe.Run(true);
            if (args is ["--attachment-limit"]) return await Checks.CheckAttachmentLimit();
            if (args.Length == 0) return await Checks.Run();
            return 2;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("Test exited " + e.GetType().Name); return 1;
        }
    }
}
