// The browser's time zone for the .NET side (Services/LocalTime.cs, through [JSImport]). The WebAssembly runtime runs without
// a time-zone database (invariant globalization, no ICU download), so TimeZoneInfo.Local is UTC there; the browser knows the
// user's zone and its daylight saving rules.

// Minutes to add to a UTC time to get the browser's local time at that moment (Berlin: 60 in winter, 120 in summer)
export function offsetMinutes(utcMilliseconds) {
    return -new Date(utcMilliseconds).getTimezoneOffset();
}
