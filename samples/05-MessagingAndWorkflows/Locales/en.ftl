ext-name = 05 Messaging & Async Workflows
ext-description = Topics, Blackboard state, typed Channel actor, live progress notifications, URI callbacks, and telemetry.

cmd-start-sync = Messaging Sample: Start Sync Workflow
    .description = Starts a tracked sync run, publishes Blackboard/Topic updates, and awaits a callback or completion.

cmd-inspect-status = Messaging Sample: Inspect Blackboard Status
    .description = Reads the current workflow state published on the shared Blackboard.

workflow-title = Sync Workflow
workflow-preparing = Preparing callback route...
workflow-waiting = Waiting for callback ({ $uri })...
workflow-already-running = A sync workflow is already in progress.
workflow-completed = Sync #{ $runId } completed ({ $detail }).
workflow-canceled = Sync #{ $runId } was canceled.
workflow-failed = Sync #{ $runId } failed: { $reason }

status-title = Blackboard Status
status-empty = No sync status has been published yet.
status-entry = Rev #{ $revision } — { $phase } ({ $detail })
status-decode-failed = Failed to decode Blackboard payload: { $reason }
