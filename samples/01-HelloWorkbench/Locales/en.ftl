ext-name = 01 Hello Workbench
ext-description = Minimal headless extension demonstrating storage, commands, notifications, dialogs, clipboard, and localization.

cmd-greet = Hello Workbench: Greet
    .description = Increments the greeting counter and offers to copy the message.

cmd-reset-counter = Hello Workbench: Reset Counter
    .description = Resets the persisted greeting counter after confirmation.

greeting-title = Hello Workbench
greeting-body = Hello, { $recipient }! (Greeting #{ $count })
action-copy = Copy
action-dismiss = Dismiss
copied-title = Copied
copied-body = Greeting copied to clipboard.

reset-confirm-title = Reset Greeting Counter
reset-confirm-body = Reset the stored greeting counter back to 0?
reset-confirm-ok = Reset
reset-done-body = Greeting counter has been reset.
