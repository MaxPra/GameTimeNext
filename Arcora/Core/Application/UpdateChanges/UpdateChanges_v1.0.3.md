# arcora 1.0.3

Control your PC from your phone.

---

## New features

- **Remote Monitoring:** a new button at the bottom right of every page opens the **quick actions**: restart or quit arcora, put the PC to sleep or shut it down. Every action asks first. While a game is being monitored, they are not available: stop the monitoring first.

> [!WARNING]
> **Shut down PC** closes all programs on the PC without asking. Unsaved work in them is lost.

## Bug fixes

- **Restart:** after a restart, arcora sometimes didn't start again. It now waits until the previous arcora has closed completely.
- **Automatic backup:** when the backup folder couldn't be reached (e.g. a drive that isn't connected), arcora crashed while closing and no backup was created. It now closes normally and skips the backup, like it already did at the start.
