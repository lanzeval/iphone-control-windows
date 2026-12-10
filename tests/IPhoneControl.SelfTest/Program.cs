using IPhoneControl.Core;

int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception("FAIL: " + name);
    checks++;
    Console.WriteLine("PASS " + name);
}
var mouse = HidReports.Mouse(1, -1234, 2345, -1);
Check(mouse.Length == 6 && mouse[0] == 1, "Mouse is six bytes with buttons first and no prefixed report ID");
Check(BitConverter.ToInt16(mouse, 1) == -1234 && BitConverter.ToInt16(mouse, 3) == 2345 && unchecked((sbyte)mouse[5]) == -1, "Signed relative motion and wheel retain direction");
var clamped = HidReports.Mouse(0, int.MinValue, int.MaxValue, int.MaxValue);
Check(BitConverter.ToInt16(clamped, 1) == -32767 && BitConverter.ToInt16(clamped, 3) == 32767 && clamped[5] == 127, "Large motion clamps to descriptor limits without wrapping");
Check(HidReports.Mouse(0, 0, 0).All(b => b == 0), "Mouse release clears buttons and carries no movement");
var keyboard = HidReports.Keyboard(2, 4);
Check(keyboard.Length == 8 && keyboard[0] == 2 && keyboard[1] == 0 && keyboard[2] == 4, "Keyboard modifier/reserved/usage layout has no prefixed report ID");
Check(HidReports.Keyboard(0).All(b => b == 0), "Keyboard release clears every usage and modifier");
bool overflowRejected = false;
try { HidReports.Keyboard(0, 1, 2, 3, 4, 5, 6, 7); } catch (ArgumentOutOfRangeException) { overflowRejected = true; }
Check(overflowRejected, "Seven-key input is rejected instead of overflowing a report");
bool usageRejected = false;
try { HidReports.Keyboard(0, 255); } catch (ArgumentOutOfRangeException) { usageRejected = true; }
Check(usageRejected, "Keyboard usages outside the descriptor range are rejected");
bool buttonsRejected = false;
try { HidReports.Mouse(8, 0, 0); } catch (ArgumentOutOfRangeException) { buttonsRejected = true; }
Check(buttonsRejected, "Undeclared mouse buttons are rejected");
Check(HidReports.TryMapCharacter('A', out var upper) && upper == new HidKey(2, 4), "Uppercase A maps to left Shift and usage A");
Check(HidReports.TryMapCharacter('@', out var symbol) && symbol == new HidKey(2, 31), "US-layout punctuation maps to Shift plus digit");
Check(!HidReports.TryMapCharacter('é', out _), "Unsupported Unicode is rejected, not silently replaced");
Check(HidReports.TryMapVirtualKey(0x25, out var left) && left == 80 && !HidReports.TryMapVirtualKey(0xFF, out _), "Virtual-key mapper handles navigation and rejects unknown keys");

// Interpret descriptor short items to verify report payload bit lengths against encoders.
int size = 0, count = 0, reportId = 0;
var bits = new Dictionary<(int Id, int Type), int>();
for (int i = 0; i < HidDescriptors.ReportMap.Length;)
{
    byte prefix = HidDescriptors.ReportMap[i++];
    int length = (prefix & 3) == 3 ? 4 : prefix & 3;
    int value = 0;
    for (int b = 0; b < length; b++) value |= HidDescriptors.ReportMap[i++] << (8 * b);
    int item = prefix & 0xFC;
    if (item == 0x74) size = value;
    else if (item == 0x94) count = value;
    else if (item == 0x84) reportId = value;
    else if (item is 0x80 or 0x90)
    {
        var key = (reportId, item);
        bits[key] = bits.GetValueOrDefault(key) + size * count;
    }
}
Check(bits[(1, 0x80)] == HidReports.KeyboardLength * 8, "Keyboard descriptor agrees with input encoder");
Check(bits[(2, 0x80)] == HidReports.MouseLength * 8, "Mouse descriptor agrees with input encoder");
Check(bits[(1, 0x90)] == 8, "Keyboard LED output descriptor is exactly one byte");
Console.WriteLine($"All {checks} offline checks passed. Bluetooth delivery and iPhone behavior are not exercised by this test.");
