using Rampastring.XNAUI.XNAControls;
using Rampastring.XNAUI;
using System;
using Rampastring.Tools;
using ClientCore;
using ClientCore.Extensions;

namespace ClientGUI
{
    public class XNAClientCheckBox : XNACheckBox, IToolTipContainer
    {
        public ToolTip ToolTip { get; private set; }

        private string _initialToolTipText;
        public string ToolTipText
        {
            get => Initialized ? ToolTip?.Text : _initialToolTipText;
            set
            {
                if (Initialized)
                    ToolTip.Text = value;
                else
                    _initialToolTipText = value;
            }
        }

        private float? _initialToolTipDelay;
        public float? ToolTipDelay
        {
            get => Initialized ? ToolTip?.Delay : _initialToolTipDelay;
            set
            {
                if (Initialized)
                    ToolTip.Delay = value;
                else
                    _initialToolTipDelay = value;
            }
        }

        public XNAClientCheckBox(WindowManager windowManager) : base(windowManager) { }

        public override void Initialize()
        {
            CheckSoundEffect = new EnhancedSoundEffect("checkbox.wav");

            base.Initialize();

            ToolTip = new ToolTip(WindowManager, this) { Text = _initialToolTipText, Delay = _initialToolTipDelay };
        }

        protected override void ParseControlINIAttribute(IniFile iniFile, string key, string value)
        {
            if (key == "ToolTip")
            {
                ToolTipText = value.FromIniString();
                return;
            }

            if (key == "ToolTipDelay")
            {
                ToolTipDelay = Math.Max(0f, Conversions.FloatFromString(value, 0f));
                return;
            }

            base.ParseControlINIAttribute(iniFile, key, value);
        }
    }
}
