using Arcora.Core.Application.Metadata.Data;
using Arcora.Core.Framework;
using Arcora.Core.Framework.Versioning;
using System.Data.SQLite;
using UIX.ViewController.Engine.Utils;

namespace Arcora.Core.Application.MigrationTasks
{
    internal abstract class NEW_MigTaskBase
    {
        #region Properties
        /// <summary>
        /// Journal ID (T1SYMIG.MGID): the class name, so a task class is never renamed after a release.
        /// </summary>
        public string Id => GetType().Name;

        protected SQLiteConnection Connection => AppEnvironment.GetDataBaseManager().GetConnection();
        #endregion

        #region Methods PUBLIC
        public void Execute(IReadOnlySet<string> appliedTaskIds)
        {
            if (appliedTaskIds.Contains(Id)) return;

            ExecuteImpl();

            TFSYMIG.MarkApplied(TFSYMIG.EntryType.Task, Id);
            FnLog.AddInfo("MainApp", $"Migration task {Id} applied.");
        }
        #endregion

        #region Methods PROTECTED
        protected abstract void ExecuteImpl();
        #endregion
    }

    // OFDOI: Remove old MigTaskBase
    internal abstract class MigTaskBase
    {
        #region Properties
        private readonly string _version;
        protected readonly bool _requireDb, _executeAlways;

        protected SQLiteConnection? _connection;
        #endregion

        public MigTaskBase(string version, bool requireDb = false, bool executeAlways = false)
        {
            _version = version;
            _requireDb = requireDb;
            _executeAlways = executeAlways;
        }

        #region Methods PUBLIC
        public void Execute()
        {
            string versionOldRaw = AppEnvironment.GetAppConfig().AppVersion;
            AppVersion currentVersion = AppEnvironment.AppVersion;
            if ((FnString.IsNullEmptyOrWhitespace(versionOldRaw) || !currentVersion.NeedsMigrationFrom(versionOldRaw, _version)) && !_executeAlways) return;

            EnsureDbOpen();

            ExecuteImpl();
        }
        #endregion

        #region Methods PROTECTED
        protected abstract void ExecuteImpl();

        protected void ExecuteOnlyWhenReallyNeeded(Action action)
        {
            string versionOldRaw = AppEnvironment.GetAppConfig().AppVersion;
            AppVersion currentVersion = AppEnvironment.AppVersion;
            if (FnString.IsNullEmptyOrWhitespace(versionOldRaw) || !currentVersion.NeedsMigrationFrom(versionOldRaw, _version)) return;

            action.Invoke();
        }
        #endregion

        #region Methods PRIVATE
        private void EnsureDbOpen()
        {
            if (!_requireDb) return;

            if (_connection is null)
                _connection = AppEnvironment.GetDataBaseManager().GetConnection();

            if (_connection.State != System.Data.ConnectionState.Open)
                _connection.Open();
        }
        #endregion
    }
}
