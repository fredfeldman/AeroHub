# Hardware Source Adapters

Sprint 11 adds the first live-input adapter surface without requiring attached SDR hardware.

`rtl-tcp-local` is a real rtl_tcp client. `file-audio-iq` is still simulated, and the scenario simulations remain for exercising status handling without hardware.

## Sources

The current source catalog contains:

- `file-audio-iq`: file/audio IQ input adapter for recorded or virtual-audio workflows.
- `rtl-tcp-local`: rtl_tcp network client for an RTL-SDR served by `rtl_tcp` (default `127.0.0.1:1234`).

## rtl_tcp

On start, `HardwareSourceManager` connects with a 5-second timeout and requires the 12-byte greeting: `RTL0`, then the tuner type and gain-step count as big-endian 32-bit values. Anything else fails the start with `HARDWARE_SOURCE_CONNECT_FAILED`. The tuner (E4000, FC0012, FC0013, FC2580, R820T, R828D) is reported as `deviceInfo`.

It then sends 5-byte commands (command byte plus big-endian 32-bit parameter): sample rate (`0x02`), frequency in Hz (`0x01`), gain mode (`0x03`, 0 automatic, 1 manual) and, for a manual gain, the gain in tenths of a dB (`0x04`). rtl_tcp never acknowledges commands, so they are re-sent after every reconnect.

The IQ stream is read in 16 KiB buffers of unsigned 8-bit interleaved I/Q. About once a second the source publishes buffers received, the mean power in dBFS (I and Q each normalised to ±1), and clipping when more than 1% of samples are at 0 or 255. Clipping also raises one `HARDWARE_SOURCE_CLIPPING` warning when it starts.

If the server closes the connection or sends nothing for 5 seconds, the source goes `Degraded` (`HARDWARE_SOURCE_DISCONNECTED`). It reconnects after 1, 2, 4, 8 and 16 seconds, and gives up as `Failed` after 5 attempts. A successful buffer resets the count. Host and port are saved in settings.

The IQ is measured, not yet demodulated: it doesn't feed the spectrum/waterfall or any decoder.

## Capabilities

Each source publishes:

- sample-rate range
- maximum bandwidth
- frequency range
- gain control names
- exclusive-ownership requirement
- stream framing model
- whether tune/control commands are acknowledged

The rtl_tcp source explicitly models fire-and-forget control and raw unsigned 8-bit interleaved IQ framing. The file/audio source models acknowledged control and timestamped audio buffers.

## Ownership

Hardware sources require an owning decoder. Exclusive sources reject a second active owner while another source is online for a decoder.

This keeps decoder/source compatibility explicit and prevents two decoders from assuming they own the same physical input.

## Metrics

Hardware source metrics include:

- configured sample rate
- configured bandwidth
- tuned frequency
- buffers received
- dropped buffers
- reconnect count
- signal level
- SNR
- queue depth
- clipping state
- last buffer timestamp

## Diagnostics

The simulated scenarios (refused while rtl_tcp is connected to a real server) are:

- `buffer-drop`
- `reconnect`
- `clipping`
- `failure`

Diagnostics are exposed through REST and SignalR so the UI can display actionable source health state.

## API

- `GET /api/hardware-sources`
- `GET /api/hardware-sources/diagnostics`
- `POST /api/hardware-sources/start`
- `POST /api/hardware-sources/{sourceId}/stop`
- `POST /api/hardware-sources/{sourceId}/simulate/{scenario}`

## Next Hardware Work

Feed the rtl_tcp IQ into the spectrum/waterfall (an FFT per frame) and into decoders, and give the file/audio source real file and sound-card input behind the same manager contract.
