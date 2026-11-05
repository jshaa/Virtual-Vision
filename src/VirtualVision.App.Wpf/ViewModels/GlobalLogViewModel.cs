using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Win32;
using VirtualVision.Core.Logging;
using VirtualVision.Core.Messaging;

namespace VirtualVision.ViewModels
{
    /// <summary>
    /// Live display of the integrated global log (every equipment's Tx/Rx/Ignored/System lines, merged).
    /// Entries is just a bounded live projection for the UI; GlobalLogService is the resilient backing
    /// store Save Log actually reads from, since it started accumulating before this ViewModel existed.
    /// </summary>
    public sealed class GlobalLogViewModel : ObservableObject
    {
        private const int MaxEntries = 5000;

        private readonly GlobalLogService _globalLogService;

        public ObservableCollection<string> Entries { get; private set; }
        public IRelayCommand SaveLogCommand { get; private set; }

        public GlobalLogViewModel(GlobalLogService globalLogService, IMessenger messenger)
        {
            _globalLogService = globalLogService;
            Entries = new ObservableCollection<string>();
            SaveLogCommand = new RelayCommand(SaveLog);

            messenger.Register<GlobalLogViewModel, CommLogEntryMessage>(this, (recipient, message) =>
            {
                Application.Current?.Dispatcher.BeginInvoke(new Action(delegate
                {
                    recipient.Entries.Add(message.Entry.ToDisplayString());
                    if (recipient.Entries.Count > MaxEntries)
                    {
                        recipient.Entries.RemoveAt(0);
                    }
                }));
            });
        }

        private void SaveLog()
        {
            var dialog = new SaveFileDialog();
            dialog.Filter = "텍스트 파일 (*.txt)|*.txt";
            dialog.FileName = string.Format("vision-line-sim-log-{0:yyyyMMdd-HHmmss}.txt", DateTime.Now);

            if (dialog.ShowDialog() == true)
            {
                var lines = _globalLogService.Snapshot().Select(e => e.ToDisplayString()).ToArray();
                File.WriteAllLines(dialog.FileName, lines);
            }
        }
    }
}
