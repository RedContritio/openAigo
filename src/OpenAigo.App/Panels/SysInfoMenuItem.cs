using System;
using System.Windows.Input;

namespace OpenAigo.App
{
    public sealed class SysInfoMenuItem : System.ComponentModel.INotifyPropertyChanged
    {
        private bool _selected;
        private string _label;

        public SysInfoMenuItem(string key, string label, Action<string> select)
        {
            Key = key;
            _label = label;
            Select = new RelayCommand(delegate { select(Key); });
        }

        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;

        public string Key { get; private set; }

        public string Label
        {
            get { return _label; }
            set
            {
                if (_label == value) return;
                _label = value;
                var handler = PropertyChanged;
                if (handler != null) handler(this, new System.ComponentModel.PropertyChangedEventArgs("Label"));
            }
        }

        public ICommand Select { get; private set; }

        public bool Selected
        {
            get { return _selected; }
            set
            {
                if (_selected == value) return;
                _selected = value;
                var handler = PropertyChanged;
                if (handler != null) handler(this, new System.ComponentModel.PropertyChangedEventArgs("Selected"));
            }
        }
    }
}
