/*
* Copyright Notice
* © [2024 - 2026] Winfxk. All rights reserved.
* The software, its source code, and all related documentation are the intellectual property of Winfxk. 
* Any reproduction or distribution of this software or any part thereof must be clearly attributed to Winfxk and the original author. 
* Unauthorized copying, reproduction, or distribution without proper attribution is strictly prohibited.
* For inquiries, support, or to request permission for use, please contact us at:
* Email: admin@winfxk.cn
* QQ: 2508543202
* Visit our homepage for more information: http://Winfxk.cn
*
* --------- Create message ---------
* Created by Visual Studio / Rider
* Author： Winfxk
* Web: http://winfxk.com
* Created Date: 2026/01/01 19:25 
*/

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace AudioBridge
{
    internal static class Program
    {
        private static WasapiLoopbackCapture _capture;
        private static IWavePlayer _playback;
        private static BufferedWaveProvider _waveBuffer;
        private static Icon _appIcon;
        private static NotifyIcon _notifyIcon;

        private struct BridgeConfig
        {
            public float Gain;
            public int LatencyMs;
        }

        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            try { _appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { _appIcon = null; }

            var enumerator = new MMDeviceEnumerator();
            var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();

            if (devices.Count < 2)
            {
                MessageBox.Show("系统检测到的活动扬声器不足 2 个，无法进行音频桥接。", "冰月音频助手", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // 1. 选择源
            var sourceDevice = ShowSimpleSelector(devices, "第一步：选择【源】设备（采集目标）");
            if (sourceDevice == null) return;

            // 2. 选择目标
            var remainingDevices = devices.Where(d => d.ID != sourceDevice.ID).ToList();
            var targetDevice = ShowSimpleSelector(remainingDevices, "第二步：选择【目标】设备（输出位置）");
            if (targetDevice == null) return;

            // 3. 配置参数
            var config = ShowConfigInput();
            if (config.LatencyMs <= 0) return;

            try
            {
                // 启动音频传输
                StartAudioTransfer(sourceDevice, targetDevice, config);
                RunStatusInterface(sourceDevice.FriendlyName, targetDevice.FriendlyName, config);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"启动失败：{ex.Message}", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                StopAudioTransfer();
            }
        }

        private static void StartAudioTransfer(MMDevice source, MMDevice target, BridgeConfig config)
        {
            _capture = new WasapiLoopbackCapture(source);

            _waveBuffer = new BufferedWaveProvider(_capture.WaveFormat)
            {
                BufferDuration = TimeSpan.FromSeconds(20),
                DiscardOnBufferOverflow = true,
                ReadFully = true
            };

            _capture.DataAvailable += (s, e) =>
            {
                if (_waveBuffer.BufferedDuration.TotalMilliseconds > config.LatencyMs * 3)
                {
                    int bytesToDiscard = (_capture.WaveFormat.AverageBytesPerSecond / 10);
                    bytesToDiscard -= bytesToDiscard % _capture.WaveFormat.BlockAlign;
                    byte[] dummy = new byte[bytesToDiscard];
                    _waveBuffer.Read(dummy, 0, dummy.Length);
                }
                _waveBuffer.AddSamples(e.Buffer, 0, e.BytesRecorded);
            };

            ISampleProvider sampleProvider = _waveBuffer.ToSampleProvider();
            var volumeProvider = new VolumeSampleProvider(sampleProvider) { Volume = config.Gain };

            ISampleProvider resampledProvider = volumeProvider;
            if (source.AudioClient.MixFormat.SampleRate != target.AudioClient.MixFormat.SampleRate)
            {
                resampledProvider = new WdlResamplingSampleProvider(volumeProvider, target.AudioClient.MixFormat.SampleRate);
            }

            ISampleProvider finalProvider = resampledProvider;
            if (source.AudioClient.MixFormat.Channels != target.AudioClient.MixFormat.Channels)
            {
                if (target.AudioClient.MixFormat.Channels == 2)
                    finalProvider = resampledProvider.ToStereo();
                else if (target.AudioClient.MixFormat.Channels == 1)
                    finalProvider = resampledProvider.ToMono();
            }

            int playbackLatency = Math.Max(50, config.LatencyMs / 2);
            _playback = new WasapiOut(target, AudioClientShareMode.Shared, true, playbackLatency);
            _playback.Init(finalProvider);

            _capture.StartRecording();

            while (_waveBuffer.BufferedDuration.TotalMilliseconds < config.LatencyMs)
            {
                Thread.Sleep(20);
                if (_capture == null) return;
            }

            _playback.Play();
        }

        private static void StopAudioTransfer()
        {
            if (_notifyIcon != null)
            {
                _notifyIcon.Visible = false;
                _notifyIcon.Dispose();
                _notifyIcon = null;
            }

            _capture?.StopRecording();
            _playback?.Stop();
            Thread.Sleep(300);
            _capture?.Dispose();
            _playback?.Dispose();
            _capture = null;
            _playback = null;
        }

        /// <summary>
        /// 运行状态界面及其消息循环
        /// </summary>
        private static void RunStatusInterface(string sourceName, string targetName, BridgeConfig config)
        {
            Form form = new Form
            {
                Text = "音频转发中 - 冰月音频助手",
                Size = new Size(450, 300),
                Icon = _appIcon,
                StartPosition = FormStartPosition.CenterScreen,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                ShowInTaskbar = true
            };

            // 配置托盘图标
            _notifyIcon = new NotifyIcon
            {
                Icon = _appIcon,
                Text = "冰月音频助手 - 转发运行中",
                Visible = false
            };

            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripMenuItem itemShow = new ToolStripMenuItem("显示主界面");
            itemShow.Click += (s, e) => {
                form.Show();
                form.WindowState = FormWindowState.Normal;
                form.ShowInTaskbar = true;
                _notifyIcon.Visible = false;
            };

            ToolStripMenuItem itemExit = new ToolStripMenuItem("停止并退出程序");
            itemExit.Click += (s, e) => form.Close();

            menu.Items.Add(itemShow);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(itemExit);

            _notifyIcon.ContextMenuStrip = menu;
            _notifyIcon.DoubleClick += (s, e) => itemShow.PerformClick();

            // UI 布局
            Panel contentPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(20) };
            string msg = $"音频桥接正在运行\n\n[源]：{sourceName}\n[目]：{targetName}\n\n当前配置：{config.Gain:F1}x 增益 / {config.LatencyMs}ms 缓冲\n状态：音频数据流传输正常";
            Label label = new Label { Text = msg, Dock = DockStyle.Fill, TextAlign = ContentAlignment.TopCenter, Font = new Font("微软雅黑", 10) };
            contentPanel.Controls.Add(label);

            Panel btnPanel = new Panel { Dock = DockStyle.Bottom, Height = 60 };
            Button btnHide = new Button
            {
                Text = "隐藏到后台",
                Width = 120,
                Height = 35,
                Left = 80,
                Top = 10,
                BackColor = Color.AliceBlue,
                Cursor = Cursors.Hand
            };
            Button btnClose = new Button
            {
                Text = "停止转发",
                Width = 120,
                Height = 35,
                Left = 230,
                Top = 10,
                BackColor = Color.MistyRose,
                Cursor = Cursors.Hand
            };

            btnHide.Click += (s, e) => {
                form.Hide();
                form.ShowInTaskbar = false;
                _notifyIcon.Visible = true;
                _notifyIcon.ShowBalloonTip(2000, "冰月音频助手", "程序已转入后台静默运行。", ToolTipIcon.Info);
            };

            btnClose.Click += (s, e) => form.Close();

            btnPanel.Controls.AddRange(new Control[] { btnHide, btnClose });
            form.Controls.AddRange(new Control[] { contentPanel, btnPanel });

            Application.Run(form);
        }

        private static BridgeConfig ShowConfigInput()
        {
            using (Form form = new Form())
            {
                form.Text = "核心参数配置 - 冰月音频助手";
                form.Size = new Size(400, 320);
                form.Icon = _appIcon;
                form.StartPosition = FormStartPosition.CenterScreen;
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.MaximizeBox = false;

                Font mainFont = new Font("微软雅黑", 9);

                Label lblGain = new Label { Text = "音量增益 (1.0 = 原声):", Left = 30, Top = 30, Width = 150, Font = mainFont };
                TextBox txtGain = new TextBox { Text = "1.5", Left = 180, Top = 28, Width = 150, Font = new Font("Consolas", 10) };

                Label lblLat = new Label { Text = "抗抖动延迟 (ms):", Left = 30, Top = 75, Width = 150, Font = mainFont };
                TextBox txtLat = new TextBox { Text = "800", Left = 180, Top = 73, Width = 150, Font = new Font("Consolas", 10) };

                Label lblWarning = new Label
                {
                    Text = "提示：延迟越大，声音越稳，但滞后感越强。\n如果你不知道这是什么，请不要动它。",
                    Left = 30,
                    Top = 115,
                    Width = 320,
                    Height = 60,
                    ForeColor = Color.DimGray,
                    Font = new Font("微软雅黑", 9, FontStyle.Italic)
                };

                Button btn = new Button
                {
                    Text = "开始转发",
                    Left = 100,
                    Top = 200,
                    Width = 180,
                    Height = 45,
                    BackColor = Color.LightGreen,
                    Font = new Font("微软雅黑", 10, FontStyle.Bold),
                    Cursor = Cursors.Hand
                };

                form.Controls.AddRange(new Control[] { lblGain, txtGain, lblLat, txtLat, lblWarning, btn });

                BridgeConfig result = new BridgeConfig { LatencyMs = -1 };

                btn.Click += (s, e) => {
                    if (float.TryParse(txtGain.Text, out float g) && int.TryParse(txtLat.Text, out int l) && g > 0 && l >= 100)
                    {
                        result.Gain = g;
                        result.LatencyMs = l;
                        form.DialogResult = DialogResult.OK;
                    }
                    else
                    {
                        MessageBox.Show("请输入正确的数值。\n增益需 > 0，延迟需 >= 100ms。", "非法输入");
                    }
                };

                return form.ShowDialog() == DialogResult.OK ? result : result;
            }
        }

        private static MMDevice ShowSimpleSelector(List<MMDevice> devices, string title)
        {
            using (Form form = new Form())
            {
                form.Text = title;
                form.Width = 550;
                form.Height = 420;
                form.Icon = _appIcon;
                form.StartPosition = FormStartPosition.CenterScreen;
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.MaximizeBox = false;

                Label label = new Label { Text = "请选择音频设备：", Dock = DockStyle.Top, Height = 50, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(10, 0, 0, 0) };
                ListBox listBox = new ListBox { Dock = DockStyle.Top, Height = 280, Font = new Font("Segoe UI", 10) };

                foreach (var d in devices)
                {
                    var format = d.AudioClient.MixFormat;
                    listBox.Items.Add($"{d.FriendlyName} [{format.SampleRate}Hz / {format.BitsPerSample}bit]");
                }

                Button btn = new Button { Text = "确定", Dock = DockStyle.Fill, Font = new Font("微软雅黑", 10, FontStyle.Bold), BackColor = Color.LightSkyBlue, Cursor = Cursors.Hand };
                btn.Click += (s, e) => { if (listBox.SelectedIndex != -1) form.DialogResult = DialogResult.OK; };

                form.Controls.Add(btn);
                form.Controls.Add(listBox);
                form.Controls.Add(label);

                return form.ShowDialog() == DialogResult.OK ? devices[listBox.SelectedIndex] : null;
            }
        }
    }
}