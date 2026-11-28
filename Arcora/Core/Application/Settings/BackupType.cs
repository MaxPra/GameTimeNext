namespace Arcora.Core.Application.Settings
{
    public class BackupType
    {
        public const string CREATE_BACKUP = "ARCORA.CREATE_BACKUP";
        public const string IMPORT_BACKUP = "ARCORA.IMPORT_BACKUP";

        public const string APP_START_BACKUP = "ARCORA.APP_START_BACKUP";
        public const string APP_CLOSED_BACKUP = "ARCORA.APP_CLOSED_BACKUP";

        /// <summary>Backup of the current data right before a backup is imported (only names the file, never stored).</summary>
        public const string BEFORE_IMPORT_BACKUP = "ARCORA.BEFORE_IMPORT_BACKUP";
    }
}
