using System;

namespace FZ4P
{
    /// <summary>
    /// 기존 1C86 DLN 클래스를 I1C86DlnInterface 형태로 감싸는 Adapter.
    /// 기존 DLN 코드를 직접 수정하지 않고도 ESP32 구현체와 동일한 인터페이스로 사용할 수 있게 합니다.
    /// </summary>
    public class DlnAdapter : IDlnInterface
    {
        private readonly DLN _dln;

        //public DlnAdapter()
        //    : this(new DLN())
        //{
        //}

        public DlnAdapter(DLN dln)
        {
            _dln = dln ?? throw new ArgumentNullException(nameof(dln));

            _dln.SwitchOn += (s, e) => SwitchOn?.Invoke(s, e);
            _dln.StopOn += (s, e) => StopOn?.Invoke(s, e);
            _dln.EMGOn += (s, e) => EMGOn?.Invoke(s, e);
            _dln.SafetyOn += (s, e) => SafetyOn?.Invoke(s, e);
        }

        public bool IsRun
        {
            get => _dln.IsRun;
            set => _dln.IsRun = value;
        }

        public bool isMoving
        {
            get => _dln.isMoving;
            set => _dln.isMoving = value;
        }

        public bool IsStop
        {
            get => _dln.IsStop;
            set => _dln.IsStop = value;
        }

        public bool IsEMG
        {
            get => _dln.IsEMG;
            set => _dln.IsEMG = value;
        }

        public bool IsSwitch
        {
            get => _dln.IsSwitch;
            set => _dln.IsSwitch = value;
        }

        public bool IsSafety
        {
            get => _dln.IsSafety;
            set => _dln.IsSafety = value;
        }

        public bool m_bOccupied
        {
            get => _dln.m_bOccupied;
            set => _dln.m_bOccupied = value;
        }

        public uint PortCount => _dln.m_PortCount;

        public event EventHandler SwitchOn;
        public event EventHandler StopOn;
        public event EventHandler EMGOn;
        public event EventHandler SafetyOn;

        public bool Init()
        {
            return _dln.Init();
        }

        public void SetError(string s)
        {
            _dln.SetError(s);
        }

        public void PowerOnOff(int port, bool IsOn = true)
        {
            _dln.PowerOnOff(port, IsOn);
        }

        public void PowerSequence(int port)
        {
            _dln.PowerSequence(port);
        }

        public void LoadSocket()
        {
            _dln.LoadSocket();
        }

        public void UnloadSocket()
        {
            _dln.UnloadSocket();
        }

        public void CoverDn()
        {
            _dln.CoverDn();
        }

        public void CoverUp()
        {
            _dln.CoverUp();
        }

        public void SetSocketSensor(bool isOn)
        {
            _dln.SetSocketSensor(isOn);
        }

        public bool GetGpioStatus(int input)
        {
            return _dln.GetGpioStatus(input);
        }

        public void IOOnOff(PostureIO id, bool isOn)
        {
            _dln.IOOnOff(id, isOn);
        }

        public bool WriteByte(int ch, int slaveAddr, int memAddr, int memCnt, byte data)
        {
            return _dln.WriteByte(ch, slaveAddr, memAddr, memCnt, data);
        }

        public bool Write2Byte(int ch, int slaveAddr, int memAddr, int memCnt, ushort data)
        {
            return _dln.Write2Byte(ch, slaveAddr, memAddr, memCnt, data);
        }

        public bool Write2Byte(int ch, int slaveAddr, int memAddr, int memCnt, short data)
        {
            return _dln.Write2Byte(ch, slaveAddr, memAddr, memCnt, data);
        }

        public bool Write4Byte(int ch, int slaveAddr, int memAddr, int memCnt, uint data)
        {
            return _dln.Write4Byte(ch, slaveAddr, memAddr, memCnt, data);
        }

        public bool Write4Byte(int ch, int slaveAddr, int memAddr, int memCnt, int data)
        {
            return _dln.Write4Byte(ch, slaveAddr, memAddr, memCnt, data);
        }

        public bool WriteArray(int ch, int slaveAddr, int memAddr, int memCnt, byte[] data)
        {
            return _dln.WriteArray(ch, slaveAddr, memAddr, memCnt, data);
        }
        public bool WriteArrayNoResponse(int ch, int slaveAddr, int memAddr, int memCnt, byte[] data)
        {
            return _dln.WriteArray(ch, slaveAddr, memAddr, memCnt, data);
        }
        public byte ReadByte(int ch, int slaveAddr, int memAddr, int memCnt)
        {
            return _dln.ReadByte(ch, slaveAddr, memAddr, memCnt);
        }

        public byte? ReadByteNull(int ch, int slaveAddr, int memAddr, int memCnt)
        {
            return _dln.ReadByteNull(ch, slaveAddr, memAddr, memCnt);
        }

        public ushort Read2Byte(int ch, int slaveAddr, int memAddr, int memCnt)
        {
            return _dln.Read2Byte(ch, slaveAddr, memAddr, memCnt);
        }

        public short Read2Byte_signed(int ch, int slaveAddr, int memAddr, int memCnt)
        {
            return _dln.Read2Byte_signed(ch, slaveAddr, memAddr, memCnt);
        }

        public uint Read4Byte(int ch, int slaveAddr, int memAddr, int memCnt)
        {
            return _dln.Read4Byte(ch, slaveAddr, memAddr, memCnt);
        }

        public int Read4Byte_signed(int ch, int slaveAddr, int memAddr, int memCnt)
        {
            return _dln.Read4Byte_signed(ch, slaveAddr, memAddr, memCnt);
        }

        public bool ReadArray(int ch, int slaveAddr, int memAddr, int memCnt, byte[] data)
        {
            return _dln.ReadArray(ch, slaveAddr, memAddr, memCnt, data);
        }

        public double GetCurrent(int ch, int mode)
        {
            return _dln.GetCurrent(ch, mode);
        }

        public void SetLEDpower(int id, int value)
        {
            _dln.SetLEDpower(id, value);
        }

        public byte[] RunInternalSequence(string cmd, byte[] payload = null)
        {
            // 기존 DLN에는 ESP32 내부 시퀀스 커맨드 개념이 없습니다.
            // 호출부에서 공통 타입을 쓰기 위한 자리만 맞춰둡니다.
            SetError($"RunInternalSequence is not supported by DlnAdapter1C86. cmd={cmd}");
            return null;
        }

        public DLN RawDln => _dln;
    }
}
