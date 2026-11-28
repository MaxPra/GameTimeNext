using Arcora.Core.Application.Metadata.Data;
using Arcora.Core.Framework;
using Arcora.Core.Framework.Config;
using Arcora.Core.Framework.UI.Dialogs;
using System.Data.SQLite;
using UIX.ViewController.Engine.Utils;

namespace Arcora.Core.Application.MigrationTasks
{
    public static class NEW_MigrationManager
    {
        /// <summary>
        /// Tasks that already ran on every database of 1.0.x (they ran on every start there). A database without journal
        /// always comes from 1.0.0 - 1.0.3 (older ones are refused at startup), so this list never changes.
        /// </summary>
        private static readonly string[] _appliedBeforeJournal =
        [
            nameof(MigTask_100b_010),   
            nameof(MigTask_100b_012)
        ];

        public static void Migrate()
        {
            HashSet<string> applied = TFSYMIG.GetApplied(TFSYMIG.EntryType.Task);
            GetTasks().ForEach(t => t.Execute(applied));

            // OFDOI: Still needed for the changelog, no longer for the migrations
            AppEnvironment.AppVersion.SetAppVersionInConfig();
        }

        internal static List<NEW_MigTaskBase> GetTasks() =>
        [
            // OFDOI
            //new MigTask_1_0_0_010(),
            //new MigTask_1_0_0_012(),
            //new MigTask_1_1_0_013(),
            //new MigTask_1_1_0_014()
        ];

        /// <summary>
        /// Writes the state of a database that has no journal yet, once: a new database gets all tasks (it has no old
        /// data), one of 1.0.x the tasks that already ran there. Tasks and marker are written in one transaction, so an
        /// interrupted start writes the baseline again on the next start.
        /// </summary>
        internal static void EnsureBaseline()
        {
            if (TFSYMIG.IsApplied(TFSYMIG.EntryType.Version, TFSYMIG.VersionKey.JournalSince)) return;

            bool isNewDatabase = AppEnvironment.GetDataBaseManager().IsNewDatabase;
            IEnumerable<string> appliedTaskIds = isNewDatabase ? GetTasks().Select(t => t.Id) : _appliedBeforeJournal;

            using SQLiteTransaction transaction = AppEnvironment.GetDataBaseManager().GetConnection().BeginTransaction();

            foreach (string taskId in appliedTaskIds)
                TFSYMIG.MarkApplied(TFSYMIG.EntryType.Task, taskId);

            TFSYMIG.MarkApplied(TFSYMIG.EntryType.Version, TFSYMIG.VersionKey.JournalSince);

            transaction.Commit();

            FnLog.AddInfo("MainApp", $"Migration journal started ({(isNewDatabase ? "new database" : "database of 1.0.x")})");
        }
    }

    // OFDOI: Remove old MigrationManager
    public class MigrationManager
    {
        public static void Migrate()
        {
            List<MigTaskBase> migrations = new List<MigTaskBase>()
            {
                new MigTask_026b_005(),
                new MigTask_033b_007(),
                new MigTask_100b_008(),
                new MigTask_100b_009(),
                new MigTask_100b_010(),
                new MigTask_100b_011(),
                new MigTask_100b_012(),
                new MigTask_110b_013(),
                new MigTask_110b_014(),
            };

            migrations.ForEach(mT =>mT.Execute());

            AppEnvironment.AppVersion.SetAppVersionInConfig();
        }

        public static void RestartArcora()
        {
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                CFMBOX cfmbox = new CFMBOX();
                cfmbox.Show(cfmbox.GetErrorMessage("GLO0018", AppConfig.Root.ApplicationName), CFMBOXResult.Ok, CFMBOXIcon.Info);

                AppEnvironment.RestartArcoraApplication();
            });
        }
    }
}
