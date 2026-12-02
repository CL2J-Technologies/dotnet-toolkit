namespace cl2j.FileStorage.Provider.Disk
{
    /// <summary>
    /// The calls <see cref="FileStorageProviderDisk"/> makes to publish a written file and to clean
    /// up after a failure, and the wait between two attempts. A seam for the tests: they make these
    /// calls fail on demand, and record the waits instead of sleeping through them.
    /// </summary>
    internal class DiskFileOperations
    {
        public virtual void Replace(string sourceFileName, string destinationFileName) =>
            File.Replace(sourceFileName, destinationFileName, destinationBackupFileName: null, ignoreMetadataErrors: true);

        public virtual void Move(string sourceFileName, string destinationFileName) =>
            File.Move(sourceFileName, destinationFileName, overwrite: true);

        public virtual void Delete(string fileName) => File.Delete(fileName);

        public virtual void Wait(int milliseconds) => Thread.Sleep(milliseconds);
    }
}
