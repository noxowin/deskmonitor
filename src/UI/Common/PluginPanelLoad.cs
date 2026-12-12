using System;
using System.Threading.Tasks;

namespace deskmonitor
{
    // UI thread only. A broker acknowledgement means the process started, not
    // that a panel snapshot is available. Late snapshots can still recover a timeout.
    internal sealed class PluginPanelLoad
    {
        private readonly Action<string, bool> _show;
        private int _generation;
        private bool _ready;

        internal PluginPanelLoad(Action<string, bool> show) => _show = show;
        internal bool Started { get; private set; }
        internal bool Pending { get; private set; }

        internal void Reset()
        {
            _generation++;
            _ready = Started = Pending = false;
            _show(null, false);
        }

        internal void Observe(bool ready)
        {
            if (_ready == ready) return;
            _ready = ready;
            _generation++;
            Started = true;
            Pending = false;
            _show(ready ? null : "插件连接已断开。", !ready);
        }

        internal async Task StartAsync(Func<Task> launch, string progress, string failure)
        {
            if (Pending) return;
            int generation = ++_generation;
            Pending = Started = true;
            _show(progress, false);
            string error = "等待插件响应超时。";
            try
            {
                await launch();
                if (generation != _generation) return;
                if (!_ready) await Task.Delay(TimeSpan.FromSeconds(8));
                else error = null;
            }
            catch (Exception ex) { error = failure + ex.Message; }
            if (generation != _generation) return;
            Pending = false;
            _show(error, error != null);
        }
    }
}
