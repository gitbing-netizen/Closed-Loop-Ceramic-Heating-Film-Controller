
#include <max6675.h>

// Hardware Pin Designations
const int THERMO_CLK = 13;
const int THERMO_CS  = 10;
const int THERMO_DO  = 12;
const int HEATER_PIN = 3;
const int FAN_PIN    = 4;

// Thermal Target Boundaries
double TARGET_TEMP = 50.0;
const double HYSTERESIS = 1.5;

// Temperature Safety Limits
const double MIN_TEMP = 20.0;
const double MAX_TEMP = 60.0;

// Serial Input
String serialInput = "";

// Initialize Thermocouple
MAX6675 thermocouple(THERMO_CLK, THERMO_CS, THERMO_DO);

void setup() {
    Serial.begin(9600);

    pinMode(HEATER_PIN, OUTPUT);
    pinMode(FAN_PIN, OUTPUT);

    digitalWrite(FAN_PIN, HIGH);
    digitalWrite(HEATER_PIN, LOW);

    Serial.println("--- 5V Micro-Chamber Controller Online ---");
    Serial.println("Enter target temperature (20-60 C):");

    delay(250);
}

// Read and process Serial Monitor input
void readSerialInput() {
    while (Serial.available() > 0) {
        char incomingChar = Serial.read();

        if (incomingChar == '\n' || incomingChar == '\r') {
            if (serialInput.length() > 0) {
                double newTarget = serialInput.toFloat();

                // Validate input
                if (newTarget >= MIN_TEMP && newTarget <= MAX_TEMP) {
                    TARGET_TEMP = newTarget;

                    Serial.print("New target temperature: ");
                    Serial.print(TARGET_TEMP);
                    Serial.println(" C");
                }
                else {
                    Serial.println("Invalid temperature. Enter 20-60 C.");
                }

                serialInput = "";
            }
        }
        else if (isDigit(incomingChar) || incomingChar == '.') {
            serialInput += incomingChar;
        }
    }
}

void loop() {
    // Check for user temperature adjustment
    readSerialInput();

    double currentTemp = thermocouple.readCelsius();

    // Safety: Turn heater OFF if reading is invalid
    if (isnan(currentTemp)) {
        digitalWrite(HEATER_PIN, LOW);

        Serial.println(
            "WARNING: Invalid thermocouple reading. Heater OFF."
        );

        delay(1000);
        return;
    }

    // Temperature Control with Hysteresis
    if (currentTemp < (TARGET_TEMP - HYSTERESIS)) {
        digitalWrite(HEATER_PIN, HIGH);
    }
    else if (currentTemp >= TARGET_TEMP) {
        digitalWrite(HEATER_PIN, LOW);
    }

    // Serial Monitor Output
    Serial.print("Chamber Temp: ");
    Serial.print(currentTemp);
    Serial.print(" C | Target: ");
    Serial.print(TARGET_TEMP);
    Serial.print(" C | Heater State: ");

    Serial.println(
        digitalRead(HEATER_PIN) == HIGH ? "ON" : "OFF"
    );

    delay(1000);
}
