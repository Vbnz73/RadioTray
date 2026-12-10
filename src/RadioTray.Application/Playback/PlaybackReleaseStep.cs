using System;

namespace RadioTray.Application.Playback
{
    /// <summary>
    /// Именованный шаг процедуры освобождения ресурсов при завершении работы.
    /// Имя используется в журнале и в сообщении об ошибке, поэтому сбой конкретного
    /// шага остаётся диагностируемым, а сам шаг выполняется не более одного раза.
    /// </summary>
    public sealed class PlaybackReleaseStep
    {
        public PlaybackReleaseStep(string name, Action execute)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Шагу завершения работы требуется имя.", nameof(name));

            Name = name;
            Execute = execute ?? throw new ArgumentNullException(nameof(execute));
        }

        /// <summary>Короткое имя шага для журнала и диагностики ошибок.</summary>
        public string Name { get; }

        /// <summary>Действие освобождения одного ресурса.</summary>
        public Action Execute { get; }
    }
}
