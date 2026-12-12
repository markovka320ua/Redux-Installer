using System.Windows;

namespace ReduxInstaller.Services
{
    public enum NotificationType
    {
        Success,
        Error,
        Warning,
        Info
    }

    public enum DialogChoice
    {
        Primary,
        Secondary,
        Dismissed
    }

    public sealed class ToastMessage
    {
        public NotificationType Type { get; init; }
        public string Title { get; init; } = "";
        public string Message { get; init; } = "";
        public bool HasMessage => !string.IsNullOrWhiteSpace(Message);
    }

    public sealed class DialogRequest
    {
        public NotificationType Type { get; init; } = NotificationType.Info;
        public string Title { get; init; } = "";
        public string Message { get; init; } = "";
        public string PrimaryText { get; init; } = "OK";
        public string? SecondaryText { get; init; }
        public bool IsDanger { get; init; }

        /// <summary>When set, the dialog shows a list of choices instead of the buttons.</summary>
        public IReadOnlyList<string>? Options { get; init; }

        internal TaskCompletionSource<(DialogChoice Choice, int OptionIndex)> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Complete(DialogChoice choice, int optionIndex = -1) => Completion.TrySetResult((choice, optionIndex));
    }

    /// <summary>
    /// UI-agnostic entry point for toasts and in-window dialogs.
    /// MainWindow listens to the events and renders them.
    /// </summary>
    public sealed class NotificationService
    {
        public static NotificationService Instance { get; } = new();

        public event Action<ToastMessage>? ToastRequested;
        public event Action<DialogRequest>? DialogRequested;

        private NotificationService()
        {
        }

        public void Toast(NotificationType type, string title, string message = "")
        {
            var toast = new ToastMessage { Type = type, Title = title, Message = message };
            RunOnUi(() => ToastRequested?.Invoke(toast));
        }

        public void ShowSuccess(string title, string message = "") => Toast(NotificationType.Success, title, message);
        public void ShowError(string title, string message = "") => Toast(NotificationType.Error, title, message);
        public void ShowWarning(string title, string message = "") => Toast(NotificationType.Warning, title, message);
        public void ShowInfo(string title, string message = "") => Toast(NotificationType.Info, title, message);

        public async Task<DialogChoice> AskAsync(DialogRequest request)
        {
            if (DialogRequested == null)
            {
                // No window yet – fall back to the system message box.
                var result = MessageBox.Show(request.Message, request.Title,
                    request.SecondaryText != null ? MessageBoxButton.OKCancel : MessageBoxButton.OK);
                return result == MessageBoxResult.OK ? DialogChoice.Primary : DialogChoice.Dismissed;
            }

            RunOnUi(() => DialogRequested?.Invoke(request));
            return (await request.Completion.Task).Choice;
        }

        public async Task<bool> ConfirmAsync(
            string title,
            string message,
            string? confirmText = null,
            string? cancelText = null,
            bool danger = false,
            NotificationType type = NotificationType.Warning)
        {
            var loc = LocalizationService.Instance;
            var choice = await AskAsync(new DialogRequest
            {
                Type = type,
                Title = title,
                Message = message,
                PrimaryText = confirmText ?? loc.GetString("CommonConfirm"),
                SecondaryText = cancelText ?? loc.GetString("CommonCancel"),
                IsDanger = danger
            });

            return choice == DialogChoice.Primary;
        }

        public Task AlertAsync(string title, string message, NotificationType type = NotificationType.Info)
        {
            return AskAsync(new DialogRequest
            {
                Type = type,
                Title = title,
                Message = message,
                PrimaryText = LocalizationService.Instance.GetString("CommonOK")
            });
        }

        /// <summary>Returns the index of the chosen option, or -1 when the dialog was dismissed.</summary>
        public async Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> options)
        {
            var request = new DialogRequest
            {
                Type = NotificationType.Info,
                Title = title,
                Message = message,
                Options = options,
                PrimaryText = LocalizationService.Instance.GetString("CommonCancel")
            };

            if (DialogRequested == null) return -1;

            RunOnUi(() => DialogRequested?.Invoke(request));
            var (choice, index) = await request.Completion.Task;
            return choice == DialogChoice.Primary && index >= 0 ? index : -1;
        }

        private static void RunOnUi(Action action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess()) action();
            else dispatcher.InvokeAsync(action);
        }
    }
}
