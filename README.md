A closed-loop temperature control system built with an Arduino microcontroller. A MOSFET handles automated power switching to regulate a 5V ceramic heating film (PI, 30mm x 40mm, 1W) based on real-time thermocouple sensor feedback. Effective control was validated across a tested range of 20–33°C. The system is housed in an aluminum enclosure with fiberglass insulation and high-temperature polyimide tape for thermal management.

Components

Arduino (microcontroller)
MAX6675 thermocouple amplifier module + K-Type thermocouple sensor
IRLB8721PBF N-Channel Power MOSFET (30V, 62A)
2N2222 NPN transistor
5V ceramic heating film (PI, 30mm x 40mm, 1W)
5V brushless cooling fan (40mm x 10mm)
5V 3A DC power supply
Aluminum enclosure (IP65, 7.40" x 4.72" x 3.07")
Fiberglass/aluminized heat shield mat
High-temperature polyimide tape
Breadboard
How it works

The Arduino reads temperature data from the MAX6675 module via SPI. When measured temperature falls below the target threshold, the Arduino triggers the MOSFET to switch power to the ceramic heating film. When the target is reached, the MOSFET cuts power. The 2N2222 transistor assists with switching logic, and the brushless fan manages thermal dissipation. This loop runs continuously to maintain temperature within the target range.
