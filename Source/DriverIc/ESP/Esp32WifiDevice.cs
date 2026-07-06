using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Threading;

namespace FZ4P
{
    /// <summary>
    /// 1C86 DLN 대체용 ESP32 Wi-Fi I/O + I2C 브릿지.
    /// ESP32 펌웨어 프로토콜:
    ///   PC -> ESP32: [4-byte little endian length] + ASCII command + payload
    ///   ESP32 -> PC: [4-byte little endian length] + response payload
    /// </summary>
    public class Esp32WifiDevice : IDlnInterface, IDisposable
    {
        private readonly string _ip;
        private readonly int _port;

        private TcpClient _client;
        private NetworkStream _stream;

        private readonly object _commLock = new object();
        private readonly object _ioLock = new object();

        private Thread _watcherThread;
        private volatile bool _watcherRun;

        private SignalDebounceLogic[] debounceLogics;

        public bool IsRun { get; set; }
        public bool isMoving { get; set; }
        public bool IsStop { get; set; }
        public bool IsEMG { get; set; }
        public bool IsSwitch { get; set; }
        public bool IsSafety { get; set; }
        public bool m_bOccupied { get; set; }
        public uint PortCount => 1;

        public event EventHandler SwitchOn;
        public event EventHandler StopOn;
        public event EventHandler EMGOn;
        public event EventHandler SafetyOn;

        public Esp32WifiDevice(string ipAddress, int port = 8080)
        {
            _ip = ipAddress;
            _port = port;

            if (!Init())
            {
                SetError("Initial connection failed. Check ESP32 Wi-Fi, IP, and power.");
            }
        }

        private static class PinMap
        {
            // 기존 DLN[1] 제어부 대체
            public const int PowerLdo = 13;

            public const int LoadA = 25;   // DLN[1].Pins[10]
            public const int LoadB = 32;   // DLN[1].Pins[20]

            public const int CoverA = 33;  // DLN[1].Pins[11]
            public const int CoverB = 26;  // DLN[1].Pins[21]

            public const int SocketInSensor = 34;   // DLN[1].Pins[12]
            public const int SocketOutSensor = 39;  // DLN[1].Pins[13]
            public const int NormalStartSwitch = 36; // DLN[1].Pins[8]

            // Posture_M용 DLN[2] 입력 대체.
            // 실제 배선에 맞게 이 네 값은 반드시 확인/수정하세요.
            public const int PostureStop = 34;         // DLN[2].Pins[1]
            public const int PostureStart = 36;        // DLN[2].Pins[2]
            public const int PostureLightCurtain = 23; // DLN[2].Pins[3]
            public const int PostureEstop = 39;        // DLN[2].Pins[5]

            // Posture_M용 DLN[2] 출력 대체.
            // ESP32 펌웨어 setup()의 outputs[]에 포함된 핀만 사용하세요.
            public const int PostureRedLamp = 27;      // DLN[2].Pins[28]
            public const int PostureOrangeLamp = 14;   // DLN[2].Pins[29]
            public const int PostureGreenLamp = 19;    // DLN[2].Pins[30]
            public const int PostureBuzzer = 18;       // DLN[2].Pins[31]
        }

        #region Init / connection

        public bool Init()
        {
            try
            {
                debounceLogics = new[]
                {
                    new SignalDebounceLogic(),
                    new SignalDebounceLogic(),
                    new SignalDebounceLogic(),
                    new SignalDebounceLogic(),
                };

                foreach (var logic in debounceLogics)
                {
                    logic.SignalChanged += SignalChanged;
                }

                if (!ConnectEngine())
                    return false;

                var res = SendAndReceive("IN", null, true);
                if (res == null || res.Length == 0 || res[0] != 1)
                {
                    SetError("ESP32 handshake failed.");
                    return false;
                }
                STATIC.Process.AddLog(0, "[ESP32] IO Connection established successfully.");
                StartWatcher();
                return true;
            }
            catch (Exception ex)
            {
                SetError("Init Exception: " + ex.Message);
                return false;
            }
        }

        private bool ConnectEngine()
        {
            try
            {
                CloseConnection();

                _client = new TcpClient();
                _client.NoDelay = true;

                var asyncResult = _client.BeginConnect(_ip, _port, null, null);
                if (!asyncResult.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(2)))
                {
                    CloseConnection();
                    SetError("Connect timeout.");
                    return false;
                }

                _client.EndConnect(asyncResult);
                _stream = _client.GetStream();
                _stream.ReadTimeout = 2000;
                _stream.WriteTimeout = 2000;
                return true;
            }
            catch (Exception ex)
            {
                CloseConnection();
                SetError("ConnectEngine Fail: " + ex.Message);
                return false;
            }
        }

        private void CloseConnection()
        {
            try { _stream?.Close(); } catch { }
            try { _client?.Close(); } catch { }
            _stream = null;
            _client = null;
        }

        public void Dispose()
        {
            _watcherRun = false;
            CloseConnection();
        }

        #endregion

        #region Packet engine

        private byte[] SendAndReceive(string cmdId, byte[] payload = null, bool isInitCall = false)
        {
            int maxRetry = isInitCall ? 0 : 1;

            for (int retry = 0; retry <= maxRetry; retry++)
            {
                lock (_commLock)
                {
                    try
                    {
                        if (!isInitCall && (_client == null || !_client.Connected || _stream == null))
                        {
                            if (!ConnectEngine())
                                continue;
                        }

                        byte[] cmdBytes = System.Text.Encoding.ASCII.GetBytes(cmdId);
                        int payloadLen = payload == null ? 0 : payload.Length;
                        int contentLen = cmdBytes.Length + payloadLen;

                        byte[] sendBuffer = new byte[4 + contentLen];
                        Buffer.BlockCopy(BitConverter.GetBytes(contentLen), 0, sendBuffer, 0, 4);
                        Buffer.BlockCopy(cmdBytes, 0, sendBuffer, 4, cmdBytes.Length);

                        if (payloadLen > 0)
                            Buffer.BlockCopy(payload, 0, sendBuffer, 4 + cmdBytes.Length, payloadLen);

                        _stream.Write(sendBuffer, 0, sendBuffer.Length);

                        byte[] header = new byte[4];
                        if (!ReadExact(_stream, header, 4))
                            throw new IOException("Response header read fail.");

                        int resLen = BitConverter.ToInt32(header, 0);
                        if (resLen < 0 || resLen > 8192)
                            throw new IOException("Invalid response length: " + resLen);

                        byte[] response = new byte[resLen];
                        if (resLen > 0 && !ReadExact(_stream, response, resLen))
                            throw new IOException("Response body read fail.");

                        return response;
                    }
                    catch (Exception ex)
                    {
                        if (isInitCall)
                            throw;

                        CloseConnection();

                        if (retry >= maxRetry)
                        {
                            SetError("Comm Fail: " + ex.Message);
                            return null;
                        }

                        Thread.Sleep(200);
                    }
                }
            }

            return null;
        }
        private bool SendOnly(string cmdId, byte[] payload = null)
        {
            lock (_commLock)
            {
                try
                {
                    if (_client == null || !_client.Connected || _stream == null)
                    {
                        if (!ConnectEngine())
                            return false;
                    }

                    byte[] cmdBytes = System.Text.Encoding.ASCII.GetBytes(cmdId);
                    int payloadLen = payload == null ? 0 : payload.Length;
                    int contentLen = cmdBytes.Length + payloadLen;

                    byte[] sendBuffer = new byte[4 + contentLen];

                    sendBuffer[0] = (byte)(contentLen & 0xFF);
                    sendBuffer[1] = (byte)((contentLen >> 8) & 0xFF);
                    sendBuffer[2] = (byte)((contentLen >> 16) & 0xFF);
                    sendBuffer[3] = (byte)((contentLen >> 24) & 0xFF);

                    Buffer.BlockCopy(cmdBytes, 0, sendBuffer, 4, cmdBytes.Length);

                    if (payloadLen > 0)
                        Buffer.BlockCopy(payload, 0, sendBuffer, 4 + cmdBytes.Length, payloadLen);

                    _stream.Write(sendBuffer, 0, sendBuffer.Length);
                    return true;
                }
                catch (Exception ex)
                {
                    CloseConnection();
                    SetError("SendOnly Fail: " + ex.Message);
                    return false;
                }
            }
        }
        private static bool ReadExact(Stream stream, byte[] buffer, int length)
        {
            int total = 0;

            while (total < length)
            {
                int read = stream.Read(buffer, total, length - total);
                if (read <= 0)
                    return false;

                total += read;
            }

            return true;
        }

        public byte[] RunInternalSequence(string cmd, byte[] payload = null)
        {
            return SendAndReceive(cmd, payload);
        }

        #endregion

        #region GPIO / pneumatic / posture IO

        public void PowerOnOff(int port, bool IsOn = true)
        {
            lock (_ioLock)
            {
                AddLog(IsOn ? "Power On" : "Power Off");
                SendGpioOutput(PinMap.PowerLdo, IsOn);
            }
        }

        public void PowerSequence(int port)
        {
            PowerOnOff(port, false);
            WaitMs(200);
            PowerOnOff(port, true);
            WaitMs(200);
        }

        public void LoadSocket()
        {
            lock (_ioLock)
            {
                SendGpioOutput(PinMap.LoadA, true);
                SendGpioOutput(PinMap.LoadB, false);
            }
        }

        public void UnloadSocket()
        {
            lock (_ioLock)
            {
                SendGpioOutput(PinMap.LoadA, false);
                SendGpioOutput(PinMap.LoadB, true);
            }
        }

        public void CoverDn()
        {
            lock (_ioLock)
            {
                SendGpioOutput(PinMap.CoverA, false);
                SendGpioOutput(PinMap.CoverB, true);
            }
        }

        public void CoverUp()
        {
            lock (_ioLock)
            {
                SendGpioOutput(PinMap.CoverA, true);
                SendGpioOutput(PinMap.CoverB, false);
            }
        }

        public void SetSocketSensor(bool isOn)
        {
            if (isOn)
                AddLog("Socket Sensor Set On");
        }

        public bool GetGpioStatus(int input)
        {
            int pin = MapInputPin(input);
            return ReadGpioInput(pin);
        }

        public void IOOnOff(PostureIO id, bool isOn)
        {
            int pin = MapPostureOutputPin(id);
            if (pin < 0)
            {
                SetError("This PostureIO is input-only or not mapped: " + id);
                return;
            }

            SendGpioOutput(pin, isOn);
        }

        private bool SendGpioOutput(int pin, bool on)
        {
            var res = SendAndReceive("O" + pin, new[] { (byte)(on ? 1 : 0) });
            return res != null && res.Length > 0 && res[0] == 1;
        }

        private bool ReadGpioInput(int pin)
        {
            var res = SendAndReceive("I" + pin);
            return res != null && res.Length > 0 && res[0] != 1;
        }

        private static int MapInputPin(int dlnPin)
        {
            switch (dlnPin)
            {
                case 8: return PinMap.NormalStartSwitch;
                case 12: return PinMap.SocketInSensor;
                case 13: return PinMap.SocketOutSensor;
                default: return dlnPin;
            }
        }

        private static int MapPostureInputPin(PostureIO io)
        {
            switch (io)
            {
                case PostureIO.START: return PinMap.PostureStart;
                case PostureIO.STOP: return PinMap.PostureStop;
                case PostureIO.ESTOP: return PinMap.PostureEstop;
                case PostureIO.LIGHT_CURTAIN: return PinMap.PostureLightCurtain;
                default: return -1;
            }
        }

        private static int MapPostureOutputPin(PostureIO io)
        {
            switch (io)
            {
                case PostureIO.RED_L: return PinMap.PostureRedLamp;
                case PostureIO.ORANGE_L: return PinMap.PostureOrangeLamp;
                case PostureIO.GREEN_L: return PinMap.PostureGreenLamp;
                case PostureIO.BUZZER: return PinMap.PostureBuzzer;
                default: return -1;
            }
        }

        #endregion

        #region Watcher / debounce events

        private void StartWatcher()
        {
            if (_watcherThread != null && _watcherThread.IsAlive)
                return;

            _watcherRun = true;

            _watcherThread = new Thread(WatchIoLoop)
            {
                IsBackground = true,
                Name = "ESP32 1C86 IO Watcher"
            };
            _watcherThread.Start();
        }

        private void WatchIoLoop()
        {
            bool postureMode = false;

            try
            {
                postureMode = STATIC.Rcp.Model.MCType == "Posture_M";
            }
            catch
            {
                postureMode = false;
            }

            bool lastStart = false;
            bool lastStop = false;
            bool lastEstop = false;
            bool lastSafety = false;

            while (_watcherRun)
            {
                try
                {
                    if (_client == null || !_client.Connected || _stream == null)
                    {
                        Thread.Sleep(500);
                        continue;
                    }

                    if (postureMode)
                    {
                        bool start = ReadGpioInput(PinMap.PostureStart);
                        bool stop = ReadGpioInput(PinMap.PostureStop);
                        bool estop = ReadGpioInput(PinMap.PostureEstop);
                        bool safety = !ReadGpioInput(PinMap.PostureLightCurtain);

                        HandleEdge(ref lastStart, start, 0, TargetSignalType.Start);
                        HandleEdge(ref lastStop, stop, 1, TargetSignalType.Stop);
                        HandleEdge(ref lastEstop, estop, 2, TargetSignalType.Emergency);
                        HandleEdge(ref lastSafety, safety, 3, TargetSignalType.Safety);

                        IsSwitch = start;
                        IsStop = stop;
                        IsEMG = estop;
                        IsSafety = safety;
                    }
                    else
                    {
                        bool start = ReadGpioInput(PinMap.NormalStartSwitch);

                        HandleEdge(ref lastStart, start, 0, TargetSignalType.Start);

                        IsSwitch = start;
                    }

                    Thread.Sleep(50);
                }
                catch
                {
                    Thread.Sleep(500);
                }
            }
        }

        private void HandleEdge(
            ref bool lastState,
            bool currentState,
            int debounceIndex,
            TargetSignalType signalType)
        {
            if (currentState == lastState)
                return;

            lastState = currentState;

            if (currentState)
            {
                Debounce(debounceIndex, signalType, false);
            }
            else
            {
                Debounce(debounceIndex, signalType, true);
            }
        }

        private void Debounce(int index, TargetSignalType targetSignalType, bool initSignal)
        {
            if (debounceLogics == null || index < 0 || index >= debounceLogics.Length)
                return;

            if (!debounceLogics[index].DebounceState)
            {
                debounceLogics[index]
                    .SetDebounceMs(100)
                    .SetTagetSignalType(targetSignalType)
                    .SetInitState(initSignal)
                    .StartSignal();

                Debug.WriteLine("Debounce On: " + targetSignalType);
            }
            else
            {
                debounceLogics[index].StopSignal();
                Debug.WriteLine("Debounce Off: " + targetSignalType);
            }
        }

        private void SignalChanged(object sender, DebounceEventArgs args)
        {
            if (!args.IsSuccess)
                return;

            switch (args.SignalType)
            {
                case TargetSignalType.Emergency:
                    if (args.SignalState) EMGOn?.Invoke(null, EventArgs.Empty);
                    break;

                case TargetSignalType.Start:
                    if (args.SignalState) SwitchOn?.Invoke(null, EventArgs.Empty);
                    break;

                case TargetSignalType.Stop:
                    if (args.SignalState) StopOn?.Invoke(null, EventArgs.Empty);
                    break;

                case TargetSignalType.Safety:
                    if (args.SignalState) SafetyOn?.Invoke(null, EventArgs.Empty);
                    break;
            }
        }

        #endregion

        #region I2C

        public bool WriteByte(int ch, int slaveAddr, int memAddr, int memCnt, byte data)
        {
            return WriteArrayNoResponse(ch, slaveAddr, memAddr, memCnt, new[] { data });
        }

        public bool Write2Byte(int ch, int slaveAddr, int memAddr, int memCnt, ushort data)
        {
            return WriteArrayNoResponse(ch, slaveAddr, memAddr, memCnt, new[]
            {
                (byte)((data >> 8) & 0xFF),
                (byte)(data & 0xFF)
            });
        }

        public bool Write2Byte(int ch, int slaveAddr, int memAddr, int memCnt, short data)
        {
            return Write2Byte(ch, slaveAddr, memAddr, memCnt, unchecked((ushort)data));
        }

        public bool Write4Byte(int ch, int slaveAddr, int memAddr, int memCnt, uint data)
        {
            return WriteArrayNoResponse(ch, slaveAddr, memAddr, memCnt, new[]
            {
                (byte)((data >> 24) & 0xFF),
                (byte)((data >> 16) & 0xFF),
                (byte)((data >> 8) & 0xFF),
                (byte)(data & 0xFF)
            });
        }

        public bool Write4Byte(int ch, int slaveAddr, int memAddr, int memCnt, int data)
        {
            return Write4Byte(ch, slaveAddr, memAddr, memCnt, unchecked((uint)data));
        }

        public bool WriteArray(int ch, int slaveAddr, int memAddr, int memCnt, byte[] data)
        {
            if (data == null)
                return false;

            if (memCnt == 1)
            {
                if (data.Length == 1)
                {
                    var res = SendAndReceive("W1", new[]
                    {
                (byte)slaveAddr,
                (byte)memAddr,
                data[0]
            });

                    return res != null && res.Length > 0 && res[0] == 1;
                }

                if (data.Length == 2)
                {
                    var res = SendAndReceive("W2", new[]
                    {
                (byte)slaveAddr,
                (byte)memAddr,
                data[0],
                data[1]
            });

                    return res != null && res.Length > 0 && res[0] == 1;
                }

                List<byte> payload = new List<byte>
        {
            (byte)slaveAddr,
            (byte)(memAddr & 0xFF),
            (byte)((memAddr >> 8) & 0xFF),
            (byte)(data.Length & 0xFF),
            (byte)((data.Length >> 8) & 0xFF)
        };

                payload.AddRange(data);

                var response = SendAndReceive("WC", payload.ToArray());
                return response != null && response.Length > 0 && response[0] == 1;
            }
            else if (memCnt == 2)
            {
                List<byte> payload = BuildExtendedWritePayload(slaveAddr, memAddr, memCnt, data);

                var response = SendAndReceive("WX", payload.ToArray());
                return response != null && response.Length > 0 && response[0] == 1;
            }
            else
            {
                SetError("Unsupported memCnt: " + memCnt);
                return false;
            }
        }
        private static List<byte> BuildExtendedWritePayload(
    int slaveAddr,
    int memAddr,
    int memCnt,
    byte[] data)
        {
            List<byte> payload = new List<byte>
    {
        (byte)slaveAddr,
        (byte)memCnt,
        (byte)((memAddr >> 8) & 0xFF),
        (byte)(memAddr & 0xFF),
        (byte)(data.Length & 0xFF),
        (byte)((data.Length >> 8) & 0xFF)
    };

            payload.AddRange(data);
            return payload;
        }

        public bool WriteArrayNoResponse(int ch, int slaveAddr, int memAddr, int memCnt, byte[] data)
        {
            if (data == null)
                return false;

            if (memCnt != 1 && memCnt != 2)
            {
                SetError("Unsupported memCnt: " + memCnt);
                return false;
            }

            List<byte> payload = BuildExtendedWritePayload(slaveAddr, memAddr, memCnt, data);

            // WXN은 ESP32 펌웨어에서 응답을 보내지 않는 명령이어야 함
            return SendOnly("WN", payload.ToArray());
        }
        public byte? ReadByteNull(int ch, int slaveAddr, int memAddr, int memCnt)
        {
            byte value = ReadByte(ch, slaveAddr, memAddr, memCnt);
            return value == byte.MaxValue ? (byte?)null : value;
        }

        public byte ReadByte(int ch, int slaveAddr, int memAddr, int memCnt)
        {
            byte[] data = new byte[1];
            return ReadArray(ch, slaveAddr, memAddr, memCnt, data) ? data[0] : byte.MaxValue;
        }

        public ushort Read2Byte(int ch, int slaveAddr, int memAddr, int memCnt)
        {
            byte[] data = new byte[2];
            if (!ReadArray(ch, slaveAddr, memAddr, memCnt, data))
                return ushort.MaxValue;

            return (ushort)((data[0] << 8) | data[1]);
        }

        public short Read2Byte_signed(int ch, int slaveAddr, int memAddr, int memCnt)
        {
            ushort value = Read2Byte(ch, slaveAddr, memAddr, memCnt);
            return value == ushort.MaxValue ? short.MinValue : unchecked((short)value);
        }

        public uint Read4Byte(int ch, int slaveAddr, int memAddr, int memCnt)
        {
            byte[] data = new byte[4];
            if (!ReadArray(ch, slaveAddr, memAddr, memCnt, data))
                return uint.MaxValue;

            return (uint)((data[0] << 24) | (data[1] << 16) | (data[2] << 8) | data[3]);
        }

        public int Read4Byte_signed(int ch, int slaveAddr, int memAddr, int memCnt)
        {
            uint value = Read4Byte(ch, slaveAddr, memAddr, memCnt);
            return value == uint.MaxValue ? int.MinValue : unchecked((int)value);
        }

        public bool ReadArray(int ch, int slaveAddr, int memAddr, int memCnt, byte[] data)
        {
            if (data == null)
                return false;

            byte[] response;

            if (memCnt == 1)
            {
                if (data.Length == 1)
                {
                    response = SendAndReceive("R1", new[]
                    {
                (byte)slaveAddr,
                (byte)memAddr
            });
                }
                else if (data.Length == 2)
                {
                    response = SendAndReceive("R2", new[]
                    {
                (byte)slaveAddr,
                (byte)memAddr
            });
                }
                else
                {
                    byte[] payload =
                    {
                (byte)slaveAddr,
                (byte)(memAddr & 0xFF),
                (byte)((memAddr >> 8) & 0xFF),
                (byte)(data.Length & 0xFF),
                (byte)((data.Length >> 8) & 0xFF)
            };

                    response = SendAndReceive("RC", payload);
                }
            }
            else if (memCnt == 2)
            {
                byte[] payload =
                {
            (byte)slaveAddr,
            2,
            (byte)((memAddr >> 8) & 0xFF), // addr high
            (byte)(memAddr & 0xFF),        // addr low
            (byte)(data.Length & 0xFF),
            (byte)((data.Length >> 8) & 0xFF)
        };

                response = SendAndReceive("RX", payload);
            }
            else
            {
                SetError("Unsupported memCnt: " + memCnt);
                return false;
            }

            if (response == null || response.Length != data.Length)
                return false;

            Buffer.BlockCopy(response, 0, data, 0, data.Length);
            return true;
        }

        public double GetCurrent(int ch, int mode)
        {
            int slave = mode == 0 ? 0x40 : 0x41;
            ushort raw = Read2Byte(ch, slave, 0x01, 1);

            if (raw == ushort.MaxValue)
                return 0;

            return raw / 10.0 + 10;
        }

        public void SetLEDpower(int id, int value)
        {
            // LED 제어는 ESP32가 아니라 기존 DLN 장치를 그대로 사용합니다.
            // ESP32는 통신, I/O, I2C 브릿지 역할만 담당합니다.
            try
            {
                if (STATIC.LightDln != null)
                {
                    STATIC.LightDln.SetLEDpower(id, value);
                    return;
                }

                SetError("Light DLN is not initialized. LED power command skipped.");
            }
            catch (Exception ex)
            {
                SetError("Light DLN SetLEDpower Fail: " + ex.Message);
            }
        }

        #endregion

        #region Helpers

        public void SetError(string s)
        {
            try
            {
                STATIC.Process.AddLog(0, "[ESP32-1C86] " + s);
            }
            catch
            {
                Debug.WriteLine("[ESP32-1C86] " + s);
            }
        }

        private void AddLog(string s)
        {
            try
            {
                STATIC.Process.AddLog(0, s);
            }
            catch
            {
                Debug.WriteLine(s);
            }
        }

        private void WaitMs(int ms)
        {
            try
            {
                Process.Wait(ms);
            }
            catch
            {
                Thread.Sleep(ms);
            }
        }

        #endregion
    }
}
