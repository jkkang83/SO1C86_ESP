using System;

namespace FZ4P
{
    public interface IGPIOOutput
    {
        void PowerOnOff(int port, bool IsOn = true);
        void PowerSequence(int port);

        void LoadSocket();
        void UnloadSocket();
        void CoverDn();
        void CoverUp();

        void SetSocketSensor(bool isOn);
        bool GetGpioStatus(int input);

        void IOOnOff(PostureIO id, bool isOn);
    }

    public interface IDlnInterface : IGPIOOutput
    {
        bool IsRun { get; set; }
        bool isMoving { get; set; }
        bool IsStop { get; set; }
        bool IsEMG { get; set; }
        bool IsSwitch { get; set; }
        bool IsSafety { get; set; }
        bool m_bOccupied { get; set; }
        uint PortCount { get; }

        event EventHandler SwitchOn;
        event EventHandler StopOn;
        event EventHandler EMGOn;
        event EventHandler SafetyOn;

        bool Init();
        void SetError(string s);

        bool WriteByte(int ch, int slaveAddr, int memAddr, int memCnt, byte data);
        bool Write2Byte(int ch, int slaveAddr, int memAddr, int memCnt, ushort data);
        bool Write2Byte(int ch, int slaveAddr, int memAddr, int memCnt, short data);
        bool Write4Byte(int ch, int slaveAddr, int memAddr, int memCnt, uint data);
        bool Write4Byte(int ch, int slaveAddr, int memAddr, int memCnt, int data);
        bool WriteArray(int ch, int slaveAddr, int memAddr, int memCnt, byte[] data);
        bool WriteArrayNoResponse(int ch, int slaveAddr, int memAddr, int memCnt, byte[] data);
        byte ReadByte(int ch, int slaveAddr, int memAddr, int memCnt);
        byte? ReadByteNull(int ch, int slaveAddr, int memAddr, int memCnt);
        ushort Read2Byte(int ch, int slaveAddr, int memAddr, int memCnt);
        short Read2Byte_signed(int ch, int slaveAddr, int memAddr, int memCnt);
        uint Read4Byte(int ch, int slaveAddr, int memAddr, int memCnt);
        int Read4Byte_signed(int ch, int slaveAddr, int memAddr, int memCnt);
        bool ReadArray(int ch, int slaveAddr, int memAddr, int memCnt, byte[] data);

        double GetCurrent(int ch, int mode);
        void SetLEDpower(int id, int value);

        byte[] RunInternalSequence(string cmd, byte[] payload = null);
    }
}
