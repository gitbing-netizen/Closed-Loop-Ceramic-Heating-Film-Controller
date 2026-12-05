using System.Diagnostics.CodeAnalysis;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Text;
using Timer = System.Windows.Forms.Timer;

namespace MicroChamberSCADA
{
    public partial class Form1 : Form
    {
        // ==========================================
        // ARDUINO FIRMWARE CONSTANTS & PIN MAPPING
        // ==========================================
        private const int THERMO_CLK = 13;
        private const int THERMO_CS = 10;
        private const int THERMO_DO = 12;
        private const int HEATER_PIN = 3;

        private const double MIN_TEMP = 20.0;
        private const double MAX_TEMP = 60.0;
        private const double DEFAULT_TARGET_TEMP = 50.0;
        private const double HYSTERESIS = 1.5;

        // ==========================================
        // DIGITAL TWIN PHYSICS & CONTROLLER STATE
        // ==========================================
        private double targetTemp = DEFAULT_TARGET_TEMP;
        private double ambientTemp = 22.0;
        private double chamberTemp = 22.0;
        private bool heaterPinHigh = false;
        private bool sensorFaultInjected = false;
        private bool controllerRunning = false;
        private int uptimeSeconds = 0;

        // Thermodynamics parameters (5V Micro-Chamber model)
        private const double HEATER_POWER_RATE = 0.95;   // °C/sec max heating rise
        private const double PASSIVE_LOSS_COEFF = 0.025; // Heat loss to ambient
        private readonly Random rng = new Random();

        // Telemetry History for Trend Chart (last 90 seconds)
        private readonly List<double> tempHistory = new List<double>();
        private readonly List<bool> heaterHistory = new List<bool>();
        private const int MAX_HISTORY = 90;

        // Timers (100ms physics tick, 1000ms Arduino loop() tick)
        private readonly Timer physicsTimer = new Timer { Interval = 100 }; // 10 Hz physics solver
        private readonly Timer arduinoLoopTimer = new Timer { Interval = 1000 }; // Exact delay(1000) from loop()

        // UI Controls
        private Panel canvasChamber;
        private Panel canvasChart;
        private RichTextBox rtbSerialMonitor;
        private Button btnPower;
        private Button btnFault;
        private Button btnDoorOpen;
        private TrackBar trkAmbient;
        private Label lblAmbientVal;
        private Label lblTempReadout;
        private Label lblSetpointInfo;
        private Label lblStateBadge;
        private Label lblPinStates;
        private Label lblSerialHeader;
        private NumericUpDown numTargetTemp;
        private ComboBox serialPortSelector;
        private Button btnRefreshPorts;
        private Button btnConnectSerial;
        private SerialPort? arduinoSerialPort;
        private readonly object serialBufferLock = new object();
        private readonly StringBuilder serialInputBuffer = new StringBuilder();

        public Form1()
        {
            InitializeSCADAInterface();

            physicsTimer.Tick += PhysicsTimer_Tick;
            arduinoLoopTimer.Tick += ArduinoLoopTimer_Tick;
            FormClosed += (s, e) => DisconnectArduino(false);

            BootArduinoController();
            RefreshSerialPorts();
        }

        [MemberNotNull(nameof(canvasChamber), nameof(canvasChart), nameof(rtbSerialMonitor),
            nameof(btnPower), nameof(btnFault), nameof(btnDoorOpen), nameof(trkAmbient),
            nameof(lblAmbientVal), nameof(lblTempReadout), nameof(lblSetpointInfo), nameof(lblStateBadge), nameof(lblPinStates),
            nameof(lblSerialHeader), nameof(numTargetTemp), nameof(serialPortSelector), nameof(btnRefreshPorts), nameof(btnConnectSerial))]
        private void InitializeSCADAInterface()
        {
            this.Text = "SCADA Digital Twin — 5V Micro-Chamber Heater Controller (20–60°C Target)";
            this.Size = new Size(1220, 760);
            this.MinimumSize = new Size(1100, 700);
            this.BackColor = Color.FromArgb(18, 22, 29);
            this.ForeColor = Color.FromArgb(226, 232, 240);
            this.Font = new Font("Segoe UI", 9.5f);
            this.DoubleBuffered = true;

            // --- TOP HEADER BAR ---
            Panel pnlHeader = new Panel
            {
                Dock = DockStyle.Top,
                Height = 56,
                BackColor = Color.FromArgb(26, 32, 44),
                Padding = new Padding(16, 10, 16, 10)
            };

            Label lblTitle = new Label
            {
                Text = "THERMAL PROCESSING CHAMBER // DIGITAL TWIN & HEATER CONTROL (20–60°C)",
                Font = new Font("Segoe UI", 13f, FontStyle.Bold),
                ForeColor = Color.FromArgb(56, 189, 248),
                AutoSize = true,
                Location = new Point(16, 15)
            };

            lblStateBadge = new Label
            {
                Text = "SYSTEM ONLINE",
                Font = new Font("Consolas", 10f, FontStyle.Bold),
                BackColor = Color.FromArgb(20, 83, 45),
                ForeColor = Color.FromArgb(74, 222, 128),
                TextAlign = ContentAlignment.MiddleCenter,
                Size = new Size(190, 30),
                Location = new Point(990, 13),
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };

            pnlHeader.Controls.Add(lblTitle);
            pnlHeader.Controls.Add(lblStateBadge);
            this.Controls.Add(pnlHeader);

            // --- LEFT PANEL: 2D CHAMBER DIGITAL TWIN & HARDWARE PINS ---
            Panel pnlLeft = new Panel
            {
                Location = new Point(16, 72),
                Size = new Size(440, 630),
                BackColor = Color.FromArgb(26, 32, 44)
            };

            Label lblTwinHeader = new Label
            {
                Text = "CHAMBER MIMIC & HARDWARE I/O",
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(148, 163, 184),
                Location = new Point(14, 12),
                AutoSize = true
            };

            canvasChamber = new Panel
            {
                Location = new Point(14, 38),
                Size = new Size(412, 310),
                BackColor = Color.FromArgb(15, 19, 25)
            };
            canvasChamber.Paint += CanvasChamber_Paint;

            lblTempReadout = new Label
            {
                Text = "22.00 °C",
                Font = new Font("Consolas", 28f, FontStyle.Bold),
                ForeColor = Color.FromArgb(56, 189, 248),
                Location = new Point(14, 356),
                Size = new Size(230, 48)
            };

            lblSetpointInfo = new Label
            {
                Text = $"TARGET: {targetTemp:F1} °C\nDEADBAND: {targetTemp - HYSTERESIS:F1} – {targetTemp:F1} °C",
                Font = new Font("Consolas", 9.5f),
                ForeColor = Color.FromArgb(148, 163, 184),
                Location = new Point(250, 360),
                Size = new Size(176, 44)
            };

            lblPinStates = new Label
            {
                Location = new Point(14, 412),
                Size = new Size(412, 68),
                Font = new Font("Consolas", 9.5f),
                BackColor = Color.FromArgb(15, 19, 25),
                ForeColor = Color.FromArgb(203, 213, 225),
                Padding = new Padding(8)
            };

            // Simulation Controls
            btnPower = new Button
            {
                Text = "REBOOT MCU",
                Location = new Point(14, 492),
                Size = new Size(130, 36),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold)
            };
            btnPower.Click += (s, e) => BootArduinoController();

            btnFault = new Button
            {
                Text = "INJECT NaN FAULT",
                Location = new Point(155, 492),
                Size = new Size(140, 36),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(185, 28, 28),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold)
            };
            btnFault.Click += (s, e) =>
            {
                sensorFaultInjected = !sensorFaultInjected;
                btnFault.Text = sensorFaultInjected ? "CLEAR NaN FAULT" : "INJECT NaN FAULT";
                btnFault.BackColor = sensorFaultInjected ? Color.FromArgb(217, 119, 6) : Color.FromArgb(185, 28, 28);
            };

            btnDoorOpen = new Button
            {
                Text = "VENT HEAT (-5°C)",
                Location = new Point(306, 492),
                Size = new Size(120, 36),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(51, 65, 85),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold)
            };
            btnDoorOpen.Click += (s, e) =>
            {
                chamberTemp = Math.Max(ambientTemp, chamberTemp - 5.0);

                if (rtbSerialMonitor is not null)
                {
                    rtbSerialMonitor.AppendText("[SIM EVENT] Chamber lid opened — rapid heat loss.\n");
                }
            };

            Label lblAmbTitle = new Label
            {
                Text = "Ambient Room Temp:",
                Location = new Point(14, 544),
                AutoSize = true,
                ForeColor = Color.FromArgb(148, 163, 184)
            };

            lblAmbientVal = new Label
            {
                Text = "22.0 °C",
                Location = new Point(365, 544),
                AutoSize = true,
                Font = new Font("Consolas", 9.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(56, 189, 248)
            };

            trkAmbient = new TrackBar
            {
                Location = new Point(14, 566),
                Size = new Size(412, 45),
                Minimum = 10,
                Maximum = 35,
                Value = 22,
                TickFrequency = 5
            };
            trkAmbient.Scroll += (s, e) =>
            {
                ambientTemp = trkAmbient.Value;
                lblAmbientVal.Text = $"{ambientTemp:F1} °C";
            };

            pnlLeft.Controls.AddRange(new Control[]
            {
                lblTwinHeader, canvasChamber, lblTempReadout, lblSetpointInfo,
                lblPinStates, btnPower, btnFault, btnDoorOpen, lblAmbTitle, lblAmbientVal, trkAmbient
            });
            this.Controls.Add(pnlLeft);

            // --- RIGHT TOP PANEL: REAL-TIME TELEMETRY TREND CHART ---
            Panel pnlRightTop = new Panel
            {
                Location = new Point(472, 72),
                Size = new Size(716, 360),
                BackColor = Color.FromArgb(26, 32, 44),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            Label lblChartTitle = new Label
            {
                Text = "LIVE THERMAL TELEMETRY & HEATER HYSTERESIS BAND (90s WINDOW)",
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(148, 163, 184),
                Location = new Point(14, 12),
                AutoSize = true
            };

            canvasChart = new Panel
            {
                Location = new Point(14, 38),
                Size = new Size(688, 308),
                BackColor = Color.FromArgb(15, 19, 25),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            canvasChart.Paint += CanvasChart_Paint;

            pnlRightTop.Controls.Add(lblChartTitle);
            pnlRightTop.Controls.Add(canvasChart);
            this.Controls.Add(pnlRightTop);

            // --- RIGHT BOTTOM PANEL: ARDUINO SERIAL MONITOR (9600 BAUD) ---
            Panel pnlRightBottom = new Panel
            {
                Location = new Point(472, 448),
                Size = new Size(716, 254),
                BackColor = Color.FromArgb(26, 32, 44),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
            };

            lblSerialHeader = new Label
            {
                Text = "ARDUINO SERIAL MONITOR (9600 BAUD)",
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(148, 163, 184),
                Location = new Point(14, 10),
                AutoSize = true
            };

            serialPortSelector = new ComboBox
            {
                Location = new Point(14, 34),
                Size = new Size(140, 28),
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(15, 19, 25),
                ForeColor = Color.FromArgb(226, 232, 240),
                Anchor = AnchorStyles.Top | AnchorStyles.Left
            };

            btnRefreshPorts = new Button
            {
                Text = "REFRESH",
                Location = new Point(166, 33),
                Size = new Size(112, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(51, 65, 85),
                ForeColor = Color.White,
                Anchor = AnchorStyles.Top | AnchorStyles.Left
            };
            btnRefreshPorts.Click += (s, e) => RefreshSerialPorts();

            btnConnectSerial = new Button
            {
                Text = "CONNECT",
                Location = new Point(290, 33),
                Size = new Size(150, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                Anchor = AnchorStyles.Top | AnchorStyles.Left
            };
            btnConnectSerial.Click += ToggleArduinoConnection;

            Button btnCopySerial = new Button
            {
                Text = "COPY OUTPUT",
                Location = new Point(452, 33),
                Size = new Size(116, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(51, 65, 85),
                ForeColor = Color.White,
                Anchor = AnchorStyles.Top | AnchorStyles.Left
            };
            btnCopySerial.Click += (s, e) => CopySerialOutput();

            Label lblTargetInput = new Label
            {
                Text = "SET °C",
                Location = new Point(580, 10),
                AutoSize = true,
                ForeColor = Color.FromArgb(148, 163, 184)
            };

            numTargetTemp = new NumericUpDown
            {
                Location = new Point(580, 34),
                Size = new Size(66, 28),
                Minimum = (decimal)MIN_TEMP,
                Maximum = (decimal)MAX_TEMP,
                DecimalPlaces = 1,
                Increment = 0.5M,
                Value = (decimal)targetTemp,
                BackColor = Color.FromArgb(15, 19, 25),
                ForeColor = Color.FromArgb(226, 232, 240)
            };

            Button btnApplyTarget = new Button
            {
                Text = "APPLY",
                Location = new Point(650, 33),
                Size = new Size(52, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White
            };
            btnApplyTarget.Click += (s, e) => ApplyTargetTemperature();

            rtbSerialMonitor = new RichTextBox
            {
                Location = new Point(14, 68),
                Size = new Size(688, 172),
                BackColor = Color.FromArgb(10, 14, 20),
                ForeColor = Color.FromArgb(74, 222, 128),
                Font = new Font("Consolas", 10f),
                BorderStyle = BorderStyle.None,
                ReadOnly = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
            };

            pnlRightBottom.Controls.AddRange(new Control[]
            {
                lblSerialHeader, serialPortSelector, btnRefreshPorts, btnConnectSerial, btnCopySerial,
                lblTargetInput, numTargetTemp, btnApplyTarget, rtbSerialMonitor
            });
            this.Controls.Add(pnlRightBottom);
        }

        private void RefreshSerialPorts()
        {
            string? selectedPort = serialPortSelector.SelectedItem as string;
            string[] availablePorts = SerialPort.GetPortNames();
            Array.Sort(availablePorts, StringComparer.OrdinalIgnoreCase);

            serialPortSelector.Items.Clear();
            foreach (string portName in availablePorts)
            {
                serialPortSelector.Items.Add(portName);
            }

            if (selectedPort is not null && serialPortSelector.Items.Contains(selectedPort))
            {
                serialPortSelector.SelectedItem = selectedPort;
            }
            else if (serialPortSelector.Items.Count > 0)
            {
                serialPortSelector.SelectedIndex = 0;
            }
        }

        private void ToggleArduinoConnection(object? sender, EventArgs e)
        {
            if (arduinoSerialPort?.IsOpen == true)
            {
                DisconnectArduino(true);
                return;
            }

            if (serialPortSelector.SelectedItem is not string portName)
            {
                MessageBox.Show(this, "Select an available COM port first.", "No COM port selected",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            SerialPort port = new SerialPort(portName, 9600, Parity.None, 8, StopBits.One)
            {
                NewLine = "\n",
                Encoding = Encoding.ASCII
            };
            port.DataReceived += ArduinoSerialPort_DataReceived;

            try
            {
                port.Open();
                arduinoSerialPort = port;
                lock (serialBufferLock)
                {
                    serialInputBuffer.Clear();
                }

                physicsTimer.Stop();
                arduinoLoopTimer.Stop();
                controllerRunning = false;
                SetSimulationControlsEnabled(false);
                btnConnectSerial.Text = "DISCONNECT";
                lblSerialHeader.Text = $"ARDUINO SERIAL MONITOR ({portName} @ 9600 BAUD)";
                LogSerial($"Connected to {portName} at 9600 baud; target input enabled.", Color.FromArgb(56, 189, 248));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException ||
                                       ex is ArgumentException || ex is InvalidOperationException)
            {
                port.DataReceived -= ArduinoSerialPort_DataReceived;
                port.Dispose();
                MessageBox.Show(this, $"Could not open {portName}: {ex.Message}", "Serial connection failed",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void DisconnectArduino(bool resumeSimulation)
        {
            SerialPort? port = arduinoSerialPort;
            arduinoSerialPort = null;

            if (port is not null)
            {
                port.DataReceived -= ArduinoSerialPort_DataReceived;
                try
                {
                    if (port.IsOpen)
                    {
                        port.Close();
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidOperationException)
                {
                    if (resumeSimulation)
                    {
                        MessageBox.Show(this, $"Error closing the serial port: {ex.Message}",
                            "Serial disconnect warning", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                finally
                {
                    port.Dispose();
                }
            }

            if (IsDisposed || !IsHandleCreated)
            {
                return;
            }

            btnConnectSerial.Text = "CONNECT";
            lblSerialHeader.Text = "ARDUINO SERIAL MONITOR (9600 BAUD)";
            SetSimulationControlsEnabled(true);

            if (resumeSimulation)
            {
                LogSerial("Disconnected; resuming simulator.", Color.FromArgb(56, 189, 248));
                controllerRunning = true;
                physicsTimer.Start();
                arduinoLoopTimer.Start();
            }
        }

        private void SetSimulationControlsEnabled(bool enabled)
        {
            btnPower.Enabled = enabled;
            btnFault.Enabled = enabled;
            btnDoorOpen.Enabled = enabled;
            trkAmbient.Enabled = enabled;
        }

        private void ApplyTargetTemperature()
        {
            targetTemp = (double)numTargetTemp.Value;
            UpdateTargetDisplays();

            SerialPort? port = arduinoSerialPort;
            if (port?.IsOpen != true)
            {
                return;
            }

            try
            {
                port.WriteLine(targetTemp.ToString("F1", CultureInfo.InvariantCulture));
                LogSerial($"Target sent to controller: {targetTemp:F1} C", Color.FromArgb(56, 189, 248));
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidOperationException || ex is TimeoutException)
            {
                DisconnectArduino(true);
                MessageBox.Show(this, $"Could not send the target temperature: {ex.Message}",
                    "Serial communication error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void UpdateTargetDisplays()
        {
            lblSetpointInfo.Text = $"TARGET: {targetTemp:F1} °C\nDEADBAND: {targetTemp - HYSTERESIS:F1} – {targetTemp:F1} °C";
            canvasChart.Invalidate();
        }

        private void ArduinoSerialPort_DataReceived(object sender, SerialDataReceivedEventArgs e)
        {
            if (sender is not SerialPort port)
            {
                return;
            }

            try
            {
                string received = port.ReadExisting();
                List<string> completeLines = new List<string>();
                lock (serialBufferLock)
                {
                    serialInputBuffer.Append(received);
                    int newlineIndex;
                    while ((newlineIndex = serialInputBuffer.ToString().IndexOf('\n')) >= 0)
                    {
                        completeLines.Add(serialInputBuffer.ToString(0, newlineIndex).TrimEnd('\r'));
                        serialInputBuffer.Remove(0, newlineIndex + 1);
                    }
                }

                foreach (string line in completeLines)
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke(new Action(() => ProcessArduinoLine(line)));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidOperationException)
            {
                if (!IsDisposed && IsHandleCreated)
                {
                    BeginInvoke(new Action(() =>
                    {
                        DisconnectArduino(true);
                        MessageBox.Show(this, $"Serial communication stopped: {ex.Message}",
                            "Serial communication error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }));
                }
            }
        }

        private void ProcessArduinoLine(string line)
        {
            bool isWarning = line.StartsWith("WARNING:", StringComparison.OrdinalIgnoreCase) ||
                             line.StartsWith("CRITICAL ERROR:", StringComparison.OrdinalIgnoreCase);
            LogSerial(line, isWarning ? Color.FromArgb(248, 113, 113) : Color.FromArgb(74, 222, 128));

            if (line.Contains("Invalid thermocouple reading", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("NaN", StringComparison.OrdinalIgnoreCase))
            {
                heaterPinHigh = false;
                UpdateStatusDisplays(double.NaN);
                RecordHistory(double.NaN, false);
                return;
            }

            const string prefix = "Chamber Temp: ";
            const string targetSeparator = " C | Target: ";
            const string stateSeparator = " C | Heater State: ";
            int targetIndex = line.IndexOf(targetSeparator, StringComparison.Ordinal);
            int stateIndex = targetIndex < 0
                ? -1
                : line.IndexOf(stateSeparator, targetIndex + targetSeparator.Length, StringComparison.Ordinal);
            if (!line.StartsWith(prefix, StringComparison.Ordinal) || targetIndex < prefix.Length ||
                stateIndex < targetIndex + targetSeparator.Length ||
                !double.TryParse(line.AsSpan(prefix.Length, targetIndex - prefix.Length),
                    NumberStyles.Float, CultureInfo.InvariantCulture, out double temperature) ||
                !double.TryParse(line.AsSpan(targetIndex + targetSeparator.Length,
                    stateIndex - targetIndex - targetSeparator.Length),
                    NumberStyles.Float, CultureInfo.InvariantCulture, out double reportedTarget))
            {
                return;
            }

            string heaterState = line[(stateIndex + stateSeparator.Length)..];
            if ((heaterState != "ON" && heaterState != "OFF") ||
                reportedTarget < MIN_TEMP || reportedTarget > MAX_TEMP)
            {
                return;
            }

            chamberTemp = temperature;
            targetTemp = reportedTarget;
            numTargetTemp.Value = (decimal)targetTemp;
            heaterPinHigh = heaterState == "ON";
            UpdateTargetDisplays();
            uptimeSeconds++;
            canvasChamber.Invalidate();
            UpdateStatusDisplays(temperature);
            RecordHistory(temperature, heaterPinHigh);
        }

        // ==========================================
        // ARDUINO SETUP() EQUIVALENT
        // ==========================================
        private void BootArduinoController()
        {
            physicsTimer.Stop();
            arduinoLoopTimer.Stop();

            sensorFaultInjected = false;
            btnFault.Text = "INJECT NaN FAULT";
            btnFault.BackColor = Color.FromArgb(185, 28, 28);

            tempHistory.Clear();
            heaterHistory.Clear();
            uptimeSeconds = 0;
            targetTemp = DEFAULT_TARGET_TEMP;
            numTargetTemp.Value = (decimal)targetTemp;
            UpdateTargetDisplays();
            rtbSerialMonitor.Clear();

            // Match setup(): heater output starts LOW.
            heaterPinHigh = false;
            controllerRunning = true;

            rtbSerialMonitor.AppendText("--- 5V Micro-Chamber Controller Online ---\n");
            rtbSerialMonitor.AppendText("Enter target temperature (20-60 C):\n");
            UpdateStatusDisplays(chamberTemp);

            physicsTimer.Start();
            arduinoLoopTimer.Start();
        }

        // ==========================================
        // CONTINUOUS THERMODYNAMIC SIMULATION (10 Hz)
        // ==========================================
        private void PhysicsTimer_Tick(object? sender, EventArgs e)
        {
            double dt = 0.1; // 100ms step

            // Heat added by 5V heating element when HEATER_PIN == HIGH
            double heatInput = heaterPinHigh ? HEATER_POWER_RATE : 0.0;

            // Newton's law of passive heat loss to ambient.
            double coolingLoss = PASSIVE_LOSS_COEFF * (chamberTemp - ambientTemp);

            chamberTemp += (heatInput - coolingLoss) * dt;
            canvasChamber.Invalidate();
        }

        // ==========================================
        // ARDUINO LOOP() EQUIVALENT (1000ms CYCLE)
        // ==========================================
        private void ArduinoLoopTimer_Tick(object? sender, EventArgs e)
        {
            if (!controllerRunning) return;
            uptimeSeconds++;

            // Simulate MAX6675 SPI Thermocouple readCelsius() with realistic +/- 0.12°C quantization noise
            double currentTemp = sensorFaultInjected
                ? double.NaN
                : Math.Round(chamberTemp + (rng.NextDouble() - 0.5) * 0.24, 2);

            // Safety behavior: turn the heater off on an invalid reading.
            if (double.IsNaN(currentTemp))
            {
                heaterPinHigh = false;
                LogSerial("WARNING: Invalid thermocouple reading. Heater OFF.", Color.FromArgb(248, 113, 113));
                UpdateStatusDisplays(currentTemp);
                RecordHistory(double.NaN, false);
                return;
            }

            // Hysteresis control: heat below target - 1.5 C and stop at the target.
            if (currentTemp < (targetTemp - HYSTERESIS))
            {
                heaterPinHigh = true;
            }
            else if (currentTemp >= targetTemp)
            {
                heaterPinHigh = false;
            }

            // Match the heater-only Arduino serial output.
            string heaterState = heaterPinHigh ? "ON" : "OFF";
            string serialLine = $"Chamber Temp: {currentTemp:F2} C | Target: {targetTemp:F2} C | Heater State: {heaterState}";
            LogSerial(serialLine, heaterPinHigh ? Color.FromArgb(251, 191, 36) : Color.FromArgb(74, 222, 128));

            UpdateStatusDisplays(currentTemp);
            RecordHistory(currentTemp, heaterPinHigh);
        }

        private void RecordHistory(double temp, bool heaterOn)
        {
            tempHistory.Add(temp);
            heaterHistory.Add(heaterOn);
            if (tempHistory.Count > MAX_HISTORY)
            {
                tempHistory.RemoveAt(0);
                heaterHistory.RemoveAt(0);
            }
            canvasChart.Invalidate();
        }

        private void UpdateStatusDisplays(double readTemp)
        {
            if (double.IsNaN(readTemp))
            {
                lblTempReadout.Text = "NaN ERROR";
                lblTempReadout.ForeColor = Color.FromArgb(248, 113, 113);
                lblStateBadge.Text = "SENSOR FAULT (SAFE)";
                lblStateBadge.BackColor = Color.FromArgb(127, 29, 29);
                lblStateBadge.ForeColor = Color.FromArgb(254, 202, 202);
            }
            else
            {
                lblTempReadout.Text = $"{readTemp:F2} °C";
                lblTempReadout.ForeColor = heaterPinHigh ? Color.FromArgb(251, 146, 60) : Color.FromArgb(56, 189, 248);

                if (heaterPinHigh)
                {
                    lblStateBadge.Text = "HEATING ACTIVE";
                    lblStateBadge.BackColor = Color.FromArgb(124, 45, 18);
                    lblStateBadge.ForeColor = Color.FromArgb(253, 186, 116);
                }
                else
                {
                    lblStateBadge.Text = "HEATER OFF / HOLD";
                    lblStateBadge.BackColor = Color.FromArgb(20, 83, 45);
                    lblStateBadge.ForeColor = Color.FromArgb(74, 222, 128);
                }
            }

            lblPinStates.Text =
                $"PIN D{HEATER_PIN} (HEATER): {(heaterPinHigh ? "HIGH [ON]" : "LOW [OFF]")}   | SPI CLK: D{THERMO_CLK}\n" +
                $"UPTIME: {uptimeSeconds}s   | SPI CS: D{THERMO_CS}   | SPI DO: D{THERMO_DO}";
        }

        private void LogSerial(string text, Color color)
        {
            rtbSerialMonitor.SelectionStart = rtbSerialMonitor.TextLength;
            rtbSerialMonitor.SelectionLength = 0;
            rtbSerialMonitor.SelectionColor = color;
            rtbSerialMonitor.AppendText(text + Environment.NewLine);
            rtbSerialMonitor.ScrollToCaret();
        }

        private void CopySerialOutput()
        {
            string output = rtbSerialMonitor.Text;
            if (string.IsNullOrWhiteSpace(output))
            {
                MessageBox.Show(this, "There is no serial monitor output to copy.",
                    "Serial monitor", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            try
            {
                Clipboard.SetText(output);
            }
            catch (ExternalException ex)
            {
                MessageBox.Show(this, $"Could not copy the serial monitor output: {ex.Message}",
                    "Clipboard error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // ==========================================
        // 2D DIGITAL TWIN CHAMBER RENDERER
        // ==========================================
        private void CanvasChamber_Paint(object? sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // Compute thermal glow color based on chamber temperature (20°C Blue -> 54°C Orange/Red)
            double norm = Math.Max(0, Math.Min(1, (chamberTemp - 20.0) / 34.0));
            int r = (int)(30 + norm * 215);
            int gr = (int)(100 - norm * 45);
            int b = (int)(200 - norm * 175);

            Rectangle chamberRect = new Rectangle(55, 45, 300, 210);
            using (LinearGradientBrush glowBrush = new LinearGradientBrush(
                chamberRect,
                Color.FromArgb(95, r, gr, b),
                Color.FromArgb(30, r, gr, b),
                LinearGradientMode.Vertical))
            {
                g.FillRectangle(glowBrush, chamberRect);
            }

            // Chamber Insulated Walls
            using (Pen wallPen = new Pen(Color.FromArgb(100, 116, 139), 4))
            {
                g.DrawRectangle(wallPen, chamberRect);
            }

            // MAX6675 Thermocouple Probe (Top Right)
            g.DrawLine(new Pen(Color.Silver, 3), 290, 30, 290, 120);
            g.FillEllipse(sensorFaultInjected ? Brushes.Red : Brushes.Cyan, 285, 116, 10, 10);
            g.DrawString("MAX6675 K-TYPE", new Font("Consolas", 8f), Brushes.LightGray, 235, 132);

            // 5V Heating Coil Element (Bottom of Chamber)
            Color coilColor = heaterPinHigh ? Color.FromArgb(255, 95, 31) : Color.FromArgb(71, 85, 105);
            using (Pen coilPen = new Pen(coilColor, 5))
            {
                Point[] coilPts =
                {
                    new Point(90, 225), new Point(115, 205), new Point(140, 225),
                    new Point(165, 205), new Point(190, 225), new Point(215, 205),
                    new Point(240, 225), new Point(265, 205), new Point(290, 225),
                    new Point(315, 205)
                };
                g.DrawLines(coilPen, coilPts);
            }
            g.DrawString(heaterPinHigh ? "HEATER ELEMENT: ENERGIZED (D3)" : "HEATER ELEMENT: IDLE (D3)",
                new Font("Consolas", 8.5f, FontStyle.Bold),
                heaterPinHigh ? Brushes.Orange : Brushes.Gray, 95, 234);
        }

        // ==========================================
        // SCADA REAL-TIME TREND CHART RENDERER
        // ==========================================
        private void CanvasChart_Paint(object? sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int padLeft = 48, padRight = 20, padTop = 20, padBottom = 28;
            int w = canvasChart.Width - padLeft - padRight;
            int h = canvasChart.Height - padTop - padBottom;

            double minT = 15.0, maxT = 65.0;
            Func<double, float> tempToY = t => (float)(padTop + h - ((t - minT) / (maxT - minT)) * h);

            // Hysteresis deadband shading.
            float yTarget = tempToY(targetTemp);
            float yLower = tempToY(targetTemp - HYSTERESIS);
            using (SolidBrush bandBrush = new SolidBrush(Color.FromArgb(35, 250, 204, 21)))
            {
                g.FillRectangle(bandBrush, padLeft, yTarget, w, yLower - yTarget);
            }

            // Grid Lines & Y-Axis Labels
            using (Pen gridPen = new Pen(Color.FromArgb(35, 51, 65, 85), 1))
            using (Font axisFont = new Font("Consolas", 8f))
            {
                for (int t = 15; t <= 65; t += 5)
                {
                    float y = tempToY(t);
                    g.DrawLine(gridPen, padLeft, y, padLeft + w, y);
                    g.DrawString($"{t}°C", axisFont, Brushes.SlateGray, 6, y - 6);
                }
            }

            // Target & Lower Hysteresis Threshold Lines
            using (Pen targetPen = new Pen(Color.FromArgb(239, 68, 68), 1.5f) { DashStyle = DashStyle.Dash })
            using (Pen hystPen = new Pen(Color.FromArgb(234, 179, 8), 1.5f) { DashStyle = DashStyle.Dot })
            {
                g.DrawLine(targetPen, padLeft, yTarget, padLeft + w, yTarget);
                g.DrawString($"{targetTemp:F1}°C OFF", new Font("Consolas", 7.5f), Brushes.Salmon, padLeft + w - 72, yTarget - 13);

                g.DrawLine(hystPen, padLeft, yLower, padLeft + w, yLower);
                g.DrawString($"{targetTemp - HYSTERESIS:F1}°C ON", new Font("Consolas", 7.5f), Brushes.Gold, padLeft + w - 66, yLower + 2);
            }

            // Plot Temperature Curve & Heater Duty Bars
            if (tempHistory.Count > 1)
            {
                float stepX = (float)w / (MAX_HISTORY - 1);

                for (int i = 0; i < heaterHistory.Count; i++)
                {
                    if (heaterHistory[i])
                    {
                        float x = padLeft + i * stepX;
                        g.FillRectangle(new SolidBrush(Color.FromArgb(70, 249, 115, 22)), x, padTop + h - 10, Math.Max(2, stepX), 10);
                    }
                }

                using (Pen curvePen = new Pen(Color.FromArgb(56, 189, 248), 2.5f))
                {
                    for (int i = 1; i < tempHistory.Count; i++)
                    {
                        if (double.IsNaN(tempHistory[i - 1]) || double.IsNaN(tempHistory[i])) continue;

                        float x1 = padLeft + (i - 1) * stepX;
                        float y1 = tempToY(tempHistory[i - 1]);
                        float x2 = padLeft + i * stepX;
                        float y2 = tempToY(tempHistory[i]);
                        g.DrawLine(curvePen, x1, y1, x2, y2);
                    }
                }
            }
        }
    }
}