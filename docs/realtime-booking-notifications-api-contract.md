# Realtime booking notifications

## Booking confirmation and delivery

The first transition of a booking to confirmed (including an insert already confirmed) writes one booking ID to the durable outbox in the same PostgreSQL transaction. The notification worker claims committed events, creates an inbox notification and its recipients in a transaction, then publishes through SignalR. Retries use the booking ID as the business key. No existing bookings are notified retroactively.

Recipients are active owners through the branch ownership record or active branch owners, managers, and staff through branch assignments, with an active role and the corresponding notification permission. A global staff role alone grants no branch inbox access. Inbox and booking-detail requests recheck current scope.

## API

All routes are authenticated and scoped to the caller. Existing match notification routes under /api/notifications continue to serve their current clients.

| Method | Route | Purpose |
| --- | --- | --- |
| GET | /api/me/notifications | List with branchId, isRead, notificationType, fromDate, toDate, search, sortDirection, page, pageSize |
| GET | /api/me/notifications/unread-count | Current unreadCount |
| GET | /api/me/notifications/recent | Newest items, limit 1 to 10 |
| POST | /api/me/notifications/{id}/read | Mark one, returning notificationId and readAt |
| POST | /api/me/notifications/mark-read | Mark up to 100 notificationIds from the current inbox |
| POST | /api/me/notifications/read-all | Mark current inbox unread rows, optionally limited by branchId, notificationType, before |
| GET | /api/me/notifications/{id}/booking | Open the booking through an inbox-owned item, requiring current booking.view on the branch |

List returns items, page, pageSize, totalItems, totalPages, unreadCount and totalInbox. Dates are inclusive calendar dates in Asia/Ho_Chi_Minh. Sort is asc or desc (default). Page size is 1 to 100, default 20. Search is limited to 200 characters. Items contain id, notificationType, title, message, branchId, branchName, bookingId, bookingCode, courtName, bookingDate, startTime, endTime, customerDisplayName, totalAmount, paymentMethod, createdAt, isRead, and readAt. Invalid filters/batches return 400. An out-of-scope notification or booking returns 404 and missing route permission returns 403.

## SignalR and client

The authorized hub is /hubs/notifications. NotificationCreated carries notificationId only. NotificationsRead invalidates the recipient's inbox across devices. Clients use the JWT subject via its NameIdentifier mapping. No private customer data travels through the hub. Clients fetch authoritative list/count via HTTP and reconcile on reconnect and through periodic refresh. A single-instance deployment does not require Redis for SignalR. For multiple instances, configure a SignalR backplane before relying on immediate delivery across instances.

The management route is /notifications. Permission seeds grant notification.view, notification.mark-read and notification.manage-own to BRANCH_OWNER, BRANCH_MANAGER and STAFF. Existing sessions may need refreshed claims to see newly introduced permissions.

## Verification

The migration was applied to local PostgreSQL. A local HTTP and SignalR smoke test exercised a temporary pending booking, confirmed it twice, and verified one notification, branch isolation, protected hub negotiation, recipient-only websocket delivery, unread counts, list filters and paging, idempotent read, read-state broadcasts, scoped bulk read, and authorized booking detail. This did not submit a live SePay webhook.

The .NET solution was built using isolated artifacts to avoid the active IDE process locking binaries. 135 backend tests passed. The frontend production build and notification file lint passed. Vitest passed 19 tests, including three focused inbox tests. A Playwright browser check with HTTP mocks covered six viewport widths, bell open/read, booking detail and the Dashboard card. Full frontend lint and application typechecking still report existing issues outside the feature. The standalone node:test booking suite also has an existing extensionless import resolution failure.

A full customer-to-operator browser test against a real payment provider and deployment to production remain unverified.
