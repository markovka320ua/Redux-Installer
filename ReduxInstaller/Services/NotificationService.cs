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

    /// <summary>A switch in a dialog with a list of things to include.</summary>
    public sealed class DialogCheck
    {
        public string Title { get; init; } = "";
        public string Detail { get; init; } = "";

        /// <summary>Short muted text next to the title (e.g. a size).</summary>
        public string Note { get; init; } = "";

        /// <summary>Resource key of an icon shown before the title ("IconTarget"…); empty for none.</summary>
        public string Icon { get; init; } = "";
        public bool IsChecked { get; set; } = true;
    }

    public sealed class DialogRequest
    {
        public NotificationType Type { get; init; } = NotificationType.Info;
        public string Title { get; init; } = "";
        public string Message { get; init; } = "";
        public string PrimaryText { get; init; } = "OK";
        public string? SecondaryText { get; init; }
        public bool IsDanger { get; init; }

        /// <summary>Resource key of the header icon; null = the icon that goes with <see cref="Type"/>.</summary>
        public string? Icon { get; init; }

        /// <summary>When set, the dialog shows a list of choices instead of the buttons.</summary>
        public IReadOnlyList<string>? Options { get; init; }

        /// <summary>When set, the dialog shows switches; the primary button needs at least one of them on.</summary>
        public IReadOnlyList<DialogCheck>? Checks { get; init; }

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

        /// <summary>Shows switches. Returns false when the dialog was dismissed; the choice is left in <paramref name="checks"/>.</summary>
        public async Task<bool> ChooseManyAsync(string title, string message, IReadOnlyList<DialogCheck> checks, string confirmText)
        {
            if (DialogRequested == null) return true; // no window: keep everything

            var request = new DialogRequest
            {
                Type = NotificationType.Info,
                Title = title,
                Message = message,
                Checks = checks,
                Icon = "IconTune",
                PrimaryText = confirmText,
                SecondaryText = LocalizationService.Instance.GetString("CommonCancel")
            };

            RunOnUi(() => DialogRequested?.Invoke(request));
            return (await request.Completion.Task).Choice == DialogChoice.Primary;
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
