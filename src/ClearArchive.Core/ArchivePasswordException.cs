namespace ClearArchive.Core;

public sealed class ArchivePasswordException : Exception
{
    public ArchivePasswordException(string message = "Enter the archive password.", Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
