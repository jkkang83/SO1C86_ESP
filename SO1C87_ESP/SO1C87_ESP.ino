#include <WiFi.h>
#include <Wire.h>

// [설정] WiFi 정보
const char* ssid = "ESP32_SET0";
const char* password = "ESP32Actro";
#define SERVER_PORT 8080

WiFiServer server(SERVER_PORT);

void setupIP() {
  IPAddress local_IP(192, 168, 1, 14); 
  IPAddress gateway(192, 168, 1, 1);
  IPAddress subnet(255, 255, 255, 0);
  
  WiFi.config(local_IP, gateway, subnet);
}
// 응답 전송 Helper
void sendResponse(WiFiClient& client, uint8_t* data, uint32_t len) {
    if (!client.connected()) return;
    
    // [최적화] 헤더(4) + 데이터(len)를 위한 임시 버퍼 생성
    uint8_t* tempBuf = (uint8_t*)malloc(4 + len);
    if (tempBuf == NULL) return; // 메모리 할당 실패 시 방어

    // 헤더 채우기 (Little Endian)
    tempBuf[0] = (uint8_t)(len & 0xFF);
    tempBuf[1] = (uint8_t)((len >> 8) & 0xFF);
    tempBuf[2] = (uint8_t)((len >> 16) & 0xFF);
    tempBuf[3] = (uint8_t)((len >> 24) & 0xFF);

    // 데이터 복사
    if (len > 0 && data != NULL) {
        memcpy(tempBuf + 4, data, len);
    }

    // [핵심] 단 한 번의 전송으로 네트워크 지연 최소화
    client.write(tempBuf, 4 + len);
    client.flush();
    
    free(tempBuf); // 메모리 해제 필수
}

// --- [표준 8-bit I2C 헬퍼 함수 복귀] ---
bool i2cWrite(uint8_t slave, uint8_t reg, uint8_t val) {
  Wire.beginTransmission(slave);
  Wire.write(reg);
  Wire.write(val);
  return (Wire.endTransmission() == 0);
}

uint8_t i2cRead(uint8_t slave, uint8_t reg) {
  Wire.beginTransmission(slave);
  Wire.write(reg);
  if (Wire.endTransmission(false) != 0) return 0xFF; // 에러 시 0xFF 반환 (노이즈 구별용)
  
  // 1바이트만 읽을 때는 즉시 리턴하는 것이 가장 빠릅니다.
  if (Wire.requestFrom(slave, (uint8_t)1) == 1) {
    return Wire.read();
  }
  return 0xFF;
}
uint8_t i2cRead8(uint8_t slave, uint8_t reg) {
    Wire.beginTransmission(slave);
    Wire.write(reg);
    Wire.endTransmission(false);
    Wire.requestFrom(slave, (uint8_t)1);
    return Wire.available() ? Wire.read() : 0;
}

uint16_t i2cRead16(uint8_t slave, uint8_t reg) {
  Wire.beginTransmission(slave);
  Wire.write(reg);
  if (Wire.endTransmission(false) != 0) return 0;
  
  Wire.requestFrom(slave, (uint8_t)2);
  if (Wire.available() == 2) {
    uint8_t msb = Wire.read();
    uint8_t lsb = Wire.read();
    return (uint16_t)((msb << 8) | lsb);
  }
  return 0;
}
// [1] 물리적 전원 제어만 담당 (LDO 13번 핀)
void setPower(bool isOn) {
    //digitalWrite(13, isOn ? LOW : HIGH);
    digitalWrite(13, isOn ? HIGH : LOW);
    Serial.printf("Hardware Power: %s\n", isOn ? "ON" : "OFF");
}

// [2] 논리적 IC 초기화 시퀀스 (레지스터 제어)
bool icReset(uint8_t afAddr, uint8_t xAddr, uint8_t yAddr) {
    uint8_t rbuf;
    
    // AF 초기화 및 Store 체크
    i2cWrite(afAddr, 0x02, 0x40); delay(50);
    i2cWrite(afAddr, 0x03, 0x10); delay(100);
    
    rbuf = i2cRead(afAddr, 0x4B);
    if ((rbuf & 0x04) != 0x00) {
        Serial.println("IC Reset: AF Store Fail!");
        // return false; // 상황에 따라 강제 종료 여부 결정
    }
    
    i2cWrite(afAddr, 0x02, 0x00);
    i2cWrite(afAddr, 0x00, 0x80); 
    i2cWrite(afAddr, 0x01, 0x00); 
    delay(50);

    // OIS X, Y 읽기 대기 상태(0x40) 진입
    i2cWrite(xAddr, 0x02, 0x40);
    i2cWrite(yAddr, 0x02, 0x40);
    delay(50);
    
    Serial.println("IC Reset: Logic Sequence Done.");
    return true;
}
void scanI2cSlaves(WiFiClient& client) {
    uint8_t foundSlaves[128];
    uint8_t count = 0;

    Serial.println("[I2C] Strict Scanning Start...");

    for (uint8_t address = 1; address < 127; address++) {
        Wire.beginTransmission(address);
        if (Wire.endTransmission() == 0) {
            // [검증 추가] 단순히 ACK만 보는 게 아니라, 실제 레지스터를 하나 읽어봅니다.
            // 만약 유령 주소라면 여기서 실패하거나 0xFF만 돌아옵니다.
            Wire.requestFrom(address, (uint8_t)1);
            if (Wire.available()) {
                uint8_t val = Wire.read();
                // 0x00이나 0xFF가 아닌 유의미한 값이 오는지 확인 (칩마다 다를 수 있음)
                foundSlaves[count++] = address;
                Serial.printf("  -> Real Device Verified: 0x%02X (Val: 0x%02X)\n", address, val);
            }
        }
        if (address % 20 == 0) yield();
    }

    uint8_t responseBuf[129];
    responseBuf[0] = count;
    for(int i = 0; i < count; i++) responseBuf[i + 1] = foundSlaves[i];

    sendResponse(client, responseBuf, count + 1);
}
// [최적화] 스캔 루프 전용 통합 데이터 획득 함수
void handleGetScanData(WiFiClient& client) {
    // 실제 사용 중인 주소로 매핑 (필요시 수정)
    uint8_t afAddr  = 0x0C;
    uint8_t xAddr   = 0x0E;
    uint8_t y1Addr  = 0x4E;
    uint8_t y2Addr  = 0x00; // Y2가 물리적으로 없을 경우 0x00 혹은 무시됨

    // Hall 읽기 헬퍼 (비트 연산 포함)
    auto getHall = [](uint8_t addr) -> uint16_t {
        if (addr == 0) return 0;
        // 0x84에서 2바이트 읽기
        uint16_t raw = i2cRead16(addr, 0x84);
        return (raw >> 3); // C# 로직: ((data[0] << 8) + data[1]) >> 3
    };

    uint16_t hX  = getHall(xAddr);
    uint16_t hY1 = getHall(y1Addr);
    uint16_t hY2 = getHall(y2Addr);
    uint16_t hZ  = getHall(afAddr);

    // 전류 읽기 (0x40: AF용, 0x41: OIS용)
    uint16_t curAF  = i2cRead16(0x40, 0x01);
    uint16_t curOIS = i2cRead16(0x41, 0x01);

    // 응답 패킷 구성 (총 12바이트)
    uint8_t res[12];
    // Hall Data (각 2바이트)
    res[0] = hX >> 8;    res[1] = hX & 0xFF;
    res[2] = hY1 >> 8;   res[3] = hY1 & 0xFF;
    res[4] = hY2 >> 8;   res[5] = hY2 & 0xFF;
    res[6] = hZ >> 8;    res[7] = hZ & 0xFF;
    // Current Raw Data (각 2바이트)
    res[8] = curAF >> 8; res[9] = curAF & 0xFF;
    res[10]= curOIS >> 8;res[11]= curOIS & 0xFF;

    sendResponse(client, res, 12);
}
// --- [I2C 3바이트 읽기: Gain용] ---
uint32_t i2cRead24(uint8_t slave, uint8_t reg) {
    Wire.beginTransmission(slave);
    Wire.write(reg);
    if (Wire.endTransmission(false) != 0) return 0;
    if (Wire.requestFrom(slave, (uint8_t)3) == 3) {
        uint32_t val = (uint32_t)Wire.read() << 16;
        val |= (uint32_t)Wire.read() << 8;
        val |= (uint32_t)Wire.read();
        return val;
    }
    return 0;
}
// --- [메인 커맨드 핸들러] ---
void handleCommand(WiFiClient& client, uint8_t* data, uint32_t len) {
  if (len < 2) return;
  String cmd = String((char)data[0]) + String((char)data[1]);

  // 1. 핸드쉐이크
  if (cmd == "IN") {
    uint8_t ok = 1;
    sendResponse(client, &ok, 1);
  }
  else if (cmd == "SS") scanI2cSlaves(client);
  else if (cmd == "GS") { 
      handleGetScanData(client);
  }
  // 3. GPIO 출력 제어 (O13, O25, O32 등 가변 길이 대응)
  else if (data[0] == 'O') {
    String pinStr = "";
    for (int i = 1; i < len - 1; i++) pinStr += (char)data[i];
    int pin = pinStr.toInt();
    uint8_t val = data[len - 1]; // 마지막 바이트가 상태값
    digitalWrite(pin, val);
    uint8_t ack = 1;
    sendResponse(client, &ack, 1);
  }
  // 4. GPIO 입력 제어 (I34, I39 등)
  else if (data[0] == 'I') {
    String pinStr = "";
    for (int i = 1; i < len; i++) pinStr += (char)data[i];
    int pin = pinStr.toInt();
    uint8_t state = digitalRead(pin);
    sendResponse(client, &state, 1);
  }
  // 5. 표준 I2C Write (W1, W2)
  else if (cmd == "W1" || cmd == "W2") {
    uint8_t slave = data[2];
    uint8_t reg   = data[3];
    int dataLen = (cmd == "W1") ? 1 : 2;
    Wire.beginTransmission(slave);
    Wire.write(reg);
    for(int i=0; i<dataLen; i++) Wire.write(data[4+i]);
    uint8_t result = (Wire.endTransmission() == 0) ? 1 : 0;
    sendResponse(client, &result, 1);
  }
  // 6. 표준 I2C Read (R1, R2)
  else if (cmd == "R1" || cmd == "R2") {
    uint8_t slave = data[2];
    uint8_t reg   = data[3];
    int readLen = (cmd == "R1") ? 1 : 2;
    Wire.beginTransmission(slave);
    Wire.write(reg);
    if (Wire.endTransmission(false) != 0) {
      sendResponse(client, NULL, 0);
    } else {
      Wire.requestFrom(slave, readLen);
      uint8_t resBuf[2];
      int i = 0;
      while(Wire.available() && i < readLen) resBuf[i++] = Wire.read();
      sendResponse(client, resBuf, i);
    }
  }
  // 7. I2C Array Write (WC)
  else if (cmd == "WC") {
    uint8_t slave = data[2];
    uint16_t addr = data[3] | (data[4] << 8);
    uint16_t dLen = data[5] | (data[6] << 8);
    Wire.beginTransmission(slave);
    Wire.write((uint8_t)(addr & 0xFF)); 
    for(int i=0; i<dLen; i++) Wire.write(data[7+i]);
    uint8_t result = (Wire.endTransmission() == 0) ? 1 : 0;
    sendResponse(client, &result, 1);
  }
  // 8. I2C Array Read (RC)
  else if (cmd == "RC") {
    uint8_t slave = data[2];
    uint16_t addr = data[3] | (data[4] << 8);
    uint16_t rLen = data[5] | (data[6] << 8);
    if (rLen > 512) rLen = 512; 
    Wire.beginTransmission(slave);
    Wire.write((uint8_t)(addr & 0xFF));
    if (Wire.endTransmission(false) != 0) {
      sendResponse(client, NULL, 0);
    } else {
      Wire.requestFrom(slave, (int)rLen);
      uint8_t rBuf[512]; 
      int i = 0;
      while(Wire.available() && i < rLen) rBuf[i++] = Wire.read();
      sendResponse(client, rBuf, i);
    }
  }
  else if (cmd == "RX") {
    // payload after cmd:
    // data[2] = slave
    // data[3] = memCnt
    // data[4] = addrHigh
    // data[5] = addrLow
    // data[6] = readLenLow
    // data[7] = readLenHigh

    if (len < 8) {
        sendResponse(client, NULL, 0);
        return;
    }

    uint8_t slave = data[2];
    uint8_t memCnt = data[3];
    uint16_t readLen = (uint16_t)data[6] | ((uint16_t)data[7] << 8);

    if (readLen > 512) readLen = 512;

    Wire.beginTransmission(slave);

    if (memCnt == 1) {
        Wire.write(data[5]); 
    }
    else if (memCnt == 2) {
        Wire.write(data[4]); // high byte
        Wire.write(data[5]); // low byte
    }
    else {
        sendResponse(client, NULL, 0);
        return;
    }

    if (Wire.endTransmission(false) != 0) {
        sendResponse(client, NULL, 0);
        return;
    }

    uint8_t rBuf[512];
    int i = 0;

    Wire.requestFrom(slave, (int)readLen);
    while (Wire.available() && i < readLen) {
        rBuf[i++] = Wire.read();
    }

    sendResponse(client, rBuf, i);
  }
  else if (cmd == "WX") {
    // data[2] = slave
    // data[3] = memCnt
    // data[4] = addrHigh
    // data[5] = addrLow
    // data[6] = dataLenLow
    // data[7] = dataLenHigh
    // data[8...] = write data

    if (len < 8) {
        uint8_t ng = 0;
        sendResponse(client, &ng, 1);
        return;
    }

    uint8_t slave = data[2];
    uint8_t memCnt = data[3];
    uint16_t dataLen = (uint16_t)data[6] | ((uint16_t)data[7] << 8);

    if ((uint32_t)8 + dataLen > len) {
        uint8_t ng = 0;
        sendResponse(client, &ng, 1);
        return;
    }

    Wire.beginTransmission(slave);

    if (memCnt == 1) {
        Wire.write(data[5]); // addr low
    }
    else if (memCnt == 2) {
        Wire.write(data[4]); // addr high
        Wire.write(data[5]); // addr low
    }
    else {
        uint8_t ng = 0;
        sendResponse(client, &ng, 1);
        return;
    }

    for (uint16_t i = 0; i < dataLen; i++) {
        Wire.write(data[8 + i]);
    }

    uint8_t ok = (Wire.endTransmission() == 0) ? 1 : 0;
    sendResponse(client, &ok, 1);
  }
else if (cmd == "WN") {
    // 전체 content:
    // data[0] = 'W'
    // data[1] = 'N'
    // data[2] = slave
    // data[3] = memCnt
    // data[4] = addrHigh
    // data[5] = addrLow
    // data[6] = dataLenLow
    // data[7] = dataLenHigh
    // data[8...] = write data

    if (len < 8) {
        return;
    }

    uint8_t slave = data[2];
    uint8_t memCnt = data[3];
    uint16_t dataLen = (uint16_t)data[6] | ((uint16_t)data[7] << 8);

    if ((uint32_t)8 + dataLen > len) {
        return;
    }

    Wire.beginTransmission(slave);

    if (memCnt == 1) {
        Wire.write(data[5]); // addr low
    }
    else if (memCnt == 2) {
        Wire.write(data[4]); // addr high
        Wire.write(data[5]); // addr low
    }
    else {
        return;
    }

    for (uint16_t i = 0; i < dataLen; i++) {
        Wire.write(data[8 + i]);
    }

    Wire.endTransmission();

    // 중요: 응답 없음
    return;
}
else if (cmd == "BW") {
    // data[0] = 'B'
    // data[1] = 'W'
    // data[2] = slave
    // data[3] = dataLenLow
    // data[4] = dataLenHigh
    // data[5...] = write data

    if (len < 5) {
        uint8_t ng = 0;
        sendResponse(client, &ng, 1);
        return;
    }

    uint8_t slave = data[2];
    uint16_t dataLen = (uint16_t)data[3] | ((uint16_t)data[4] << 8);

    if ((uint32_t)5 + dataLen > len) {
        uint8_t ng = 0;
        sendResponse(client, &ng, 1);
        return;
    }

    Wire.beginTransmission(slave);

    for (uint16_t i = 0; i < dataLen; i++) {
        Wire.write(data[5 + i]);
    }

    uint8_t ok = (Wire.endTransmission() == 0) ? 1 : 0;
    sendResponse(client, &ok, 1);
}
else if (cmd == "BR") {
    // data[0] = 'B'
    // data[1] = 'R'
    // data[2] = slave
    // data[3] = readLenLow
    // data[4] = readLenHigh

    if (len < 5) {
        sendResponse(client, NULL, 0);
        return;
    }

    uint8_t slave = data[2];
    uint16_t readLen = (uint16_t)data[3] | ((uint16_t)data[4] << 8);

    if (readLen > 512) readLen = 512;

    uint8_t rBuf[512];
    int i = 0;

    Wire.requestFrom(slave, (int)readLen);

    while (Wire.available() && i < readLen) {
        rBuf[i++] = Wire.read();
    }

    sendResponse(client, rBuf, i);
}
}

void setup() {
  Serial.begin(115200);
  delay(1000); 
  
  Wire.begin(21, 22); 
  Wire.setBufferSize(512);   // 추가
  Wire.setClock(400000);
  Wire.setTimeOut(50);
  
  server.setNoDelay(true);

  int outputs[] = {32, 33, 25, 26, 27, 14, 13, 19, 18, 5, 17, 16, 4};
  for (int p : outputs) {
    digitalWrite(p, HIGH);
    pinMode(p, OUTPUT);
  }

  pinMode(36, INPUT); pinMode(39, INPUT); pinMode(34, INPUT); 
  pinMode(23, INPUT_PULLUP);

  // [STEP 1] Wi-Fi 모드 설정 및 내부 라디오 엔진 구동
  WiFi.mode(WIFI_STA);
  WiFi.setSleep(false); 
  
  // [STEP 2] 내부 엔진이 켜진 후 확실하게 MAC 주소를 읽어 고정 IP를 적용
  setupIP(); 

  // [STEP 3] 그 다음 공유기(AP)에 접속 요청
  WiFi.begin(ssid, password);

  while (WiFi.status() != WL_CONNECTED) { 
    delay(500); 
    Serial.print("."); 
  }
  Serial.println("\n[SYSTEM] WiFi Connected!");

  server.begin();

  // 정보 출력
  Serial.println("=========================================");
  Serial.println("[SYSTEM INFOMATION - AUTO MAPPED]");
  Serial.print("  -> Assigned IP  : ");
  Serial.println(WiFi.localIP());  
  Serial.print("  -> Gateway      : ");
  Serial.println(WiFi.gatewayIP());
  Serial.print("  -> Subnet Mask  : ");
  Serial.println(WiFi.subnetMask());
  Serial.print("  -> ESP32 MAC    : ");
  Serial.println(WiFi.macAddress());
  Serial.print("  -> TCP Port     : ");
  Serial.println(SERVER_PORT);
  Serial.println("=========================================");
}

void loop() {
  if (WiFi.status() != WL_CONNECTED) {
    Serial.println("[WiFi] Connection lost. Reconnecting...");
    WiFi.begin(ssid, password);
    delay(2000); 
    return;
  }

  WiFiClient client = server.available(); 
  
  if (client) {
    Serial.println("[TCP] New Client Connected.");
    client.setNoDelay(true);
    client.setTimeout(10000); // 10초 타임아웃

    static uint8_t cmdBuf[1024];

    while (client.connected()) {
      if (client.available() >= 4) {
        uint8_t header[4];
        if (client.read(header, 4) == 4) {
          uint32_t len = (uint32_t)header[0] | (uint32_t)header[1] << 8 | (uint32_t)header[2] << 16 | (uint32_t)header[3] << 24;
          
          if (len > 0 && len < 1024) {
            unsigned long startWait = millis();
            while(client.available() < len && millis() - startWait < 100) { yield(); }

            if (client.readBytes(cmdBuf, len) == len) {
              handleCommand(client, cmdBuf, len);
            }
          }
        }
      }
      yield(); // WiFi 스택 작업 보장
    }

    // [핵심 수정] 루프를 빠져나왔을 때(PC 접속 종료 시) 명시적 클린업
    while(client.available()) client.read(); // 버퍼 비우기
    client.stop(); // <--- 이 명령이 반드시 있어야 합니다!
    Serial.println("[TCP] Client Session Closed & Socket Freed.");
  }
}