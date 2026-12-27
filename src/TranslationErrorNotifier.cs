using System.Collections.Generic;
using RSTGameTranslation.Learning.Bridge;

namespace RSTGameTranslation
{
    /// <summary>
    /// Surfaces translation service errors at most once per failure streak as a
    /// non-modal warning on the EngineStatusBadge (never flooding the user with modal dialogs).
    /// </summary>
    public static class TranslationErrorNotifier
    {
        private static readonly HashSet<string> _notifiedServices = new HashSet<string>();
        private static readonly object _lock = new object();

        public static int NotificationCount { get; private set; }

        /// <summary>
        /// Report a non-modal error once per failure streak for this service.
        /// </summary>
        public static void ShowOnce(string service, string message, string title)
        {
            lock (_lock)
            {
                if (!_notifiedServices.Add(service)) return;
                NotificationCount++;
            }

            // Never pop modal MessageBox loops; surface a single non-modal warning on EngineStatusBadge
            // and log only the operational error code (never prompt/text/key).
            LearningBridge.Instance.Logger.Warn("translation_error_surfaced", engine: service, errorCode: "PROVIDER_ERROR");
            LearningBridge.Instance.ReportBudgetBlocked(service, string.IsNullOrWhiteSpace(title) ? "PROVIDER_ERROR" : title);
        }

        /// <summary>
        /// Re-arm the notification for this service after a successful translation.
        /// </summary>
        public static void Reset(string service)
        {
            lock (_lock)
            {
                _notifiedServices.Remove(service);
            }
            LearningBridge.Instance.ClearBudgetBlocked();
        }
    }
}
