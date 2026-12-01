namespace DTIOneLink.Services
{
    // Where submitted proof files are stored, so a page can say plainly that
    // a file is gone instead of embedding a "Page Not Found" preview. That
    // happens if the database is restored or moved without App_Data.
    public static class ProofFiles
    {
        public static bool Exists(string? storedFileName) =>
            !string.IsNullOrWhiteSpace(storedFileName) &&
            File.Exists(Path.Combine(Directory.GetCurrentDirectory(), "App_Data", "ProofUploads",
                Path.GetFileName(storedFileName)));
    }
}
