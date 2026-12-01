namespace OpenAigo.App
{
    public sealed class InfoRow
    {
        public InfoRow(string kind, string text, string key, string value)
        {
            Kind = kind;
            Text = text;
            Key = key;
            Value = value;
        }

        /// <summary>取值只有 "group" / "pair" / "divider" 三种。</summary>
        public string Kind { get; private set; }

        public string Text { get; private set; }

        public string Key { get; private set; }

        public string Value { get; private set; }
    }
}
