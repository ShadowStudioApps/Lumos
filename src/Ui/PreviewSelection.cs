using System;
using System.Drawing;
using System.Windows.Forms;

namespace Prism
{
    sealed partial class MainForm
    {
        // Only these lighting values are copied. Device configuration, retries and
        // settings saves always use the committed settings instance.
        Settings draft;
        Settings DisplaySettings { get { return draft ?? settings; } }
        IEffect activeEffect;
        readonly Label sideEffectName = new Label { AutoSize = false, AutoEllipsis = true,
            Font = new Font("Segoe UI", 12.5f, FontStyle.Bold), ForeColor = LumosTheme.Text,
            UseMnemonic = false, Margin = Padding.Empty };
        readonly Label previewState = new Label { AutoSize = false, AutoEllipsis = true,
            Font = new Font("Segoe UI", 8.5f), ForeColor = LumosTheme.Muted,
            UseMnemonic = false, Margin = Padding.Empty };
        readonly Label brightnessHint = new Label { AutoSize = false, AutoEllipsis = true,
            Font = new Font("Segoe UI", 8.2f), ForeColor = LumosTheme.Muted,
            UseMnemonic = false, Margin = Padding.Empty };
        readonly LumosButton applyPreview = new LumosButton { Text = "Apply to all devices", Primary = true };
        readonly LumosButton cancelPreview = new LumosButton { Text = "Cancel preview" };

        void SelectPreview(string id)
        {
            if (!effectCards.ContainsKey(id)) return;
            var candidate = softwareEffects.Find(e => IsEffect(e.Id, id));
            if (candidate == activeEffect)
            {
                CancelPreview();
                return;
            }
            if (draft == null)
                draft = new Settings { Brightness = settings.Brightness, Speed = settings.Speed,
                    Color = settings.Color, Off = false };
            draft.SoftwareEffect = id;
            SyncPreviewControls();
        }

        void SyncPreviewControls()
        {
            loading = true;
            try
            {
                brightness.Value = DisplaySettings.Brightness;
                speed.Value = DisplaySettings.Speed;
                UpdateColorButton();
            }
            finally { loading = false; }
            UpdateLightingControls();
        }

        void CancelPreview()
        {
            draft = null;
            SyncPreviewControls();
        }

        void ApplyPreview()
        {
            if (draft == null) return;
            if (showColor && hexBox.Text != CustomFiles.Hex(draft.Color) && !ApplyHex()) return;
            debounce.Stop();
            settings.SoftwareEffect = draft.SoftwareEffect;
            settings.Effect = Effect.Static;
            settings.Brightness = draft.Brightness;
            settings.Speed = draft.Speed;
            settings.Color = draft.Color;
            settings.Off = draft.Off;
            activeEffect = softwareEffects.Find(e => IsEffect(e.Id, settings.SoftwareEffect));
            lighting.UseEffects(softwareEffects);
            draft = null;
            ApplyNow();
        }
    }
}
