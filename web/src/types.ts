export type Role = "Student" | "Parent" | "Teacher" | "Support" | "TeacherReviewer" | "Finance" | "Admin";
export type LessonMode = "None" | "Home" | "Online" | "Both";
export type BookingStatus =
  | "PendingTeacherApproval" | "PendingPayment" | "Confirmed" | "InProgress" | "Completed"
  | "Disputed" | "Rejected" | "Expired" | "Cancelled";

export interface UserSummary { id: string; displayName: string; roles: Role[]; permissions?: string[] | null; hasAvatar?: boolean; avatarVersion?: number | null }
export interface PermissionInfo { code: string; descriptionAr: string }
export interface CustomRole { name: string; permissions: string[]; memberCount: number }
export interface StaffUser { userId: string; identifier: string; displayName: string; isSuspended: boolean; twoFactorEnabled: boolean; builtInRoles: string[]; customRoles: string[] }
export interface CreatedStaff { user: StaffUser; temporaryPassword: string }
export interface LoginResponse { accessToken: string; expiresAtUtc: string; user: UserSummary; consentRequired: boolean }
export interface Paged<T> { items: T[]; page: number; pageSize: number; totalCount: number }

export interface Subject { id: number; nameAr: string; nameEn: string; category: string; isActive: boolean }
export interface Stage { id: number; nameAr: string; nameEn: string; track: string | null; sortOrder: number; isActive: boolean }
export interface Receipt {
  receiptNumber: string; issuedAtUtc: string; bookingId: string; payerName: string; teacherName: string; subjectNameAr: string;
  mode: LessonMode; lessonStartUtc: string; lessonEndUtc: string; amount: number; refundedAmount: number; netAmount: number;
  currency: string; paymentStatus: string; notice: string;
}
export interface City { id: number; nameAr: string; nameEn: string; isActive: boolean }
export interface District { id: number; cityId: number; nameAr: string; nameEn: string; isActive: boolean }

export interface TeacherCard {
  id: string; displayName: string; bioExcerpt: string; gender: string | null; modes: LessonMode;
  subjects: { id: number; nameAr: string }[]; minPrice: number | null; currency: string;
  ratingAverage: number | null; ratingCount: number; isVerified: boolean; nextAvailableUtc: string | null; hasAvatar?: boolean;
}
export interface PublicOffer {
  subjectId: number; subjectNameAr: string; subjectNameEn: string; stageId: number; stageNameAr: string;
  mode: LessonMode; price: number; currency: string; durationMinutes: number;
}
export interface TeacherPublic {
  id: string; displayName: string; bio: string; experience: string; languages: string[]; gender: string | null;
  modes: LessonMode; offers: PublicOffer[]; ratingAverage: number | null; ratingCount: number; isVerified: boolean; hasAvatar?: boolean;
}
export interface Slot {
  slotId: string; startUtc: string; endUtc: string; startLocal: string; endLocal: string; durationMinutes: number; mode: LessonMode;
}
export interface Address {
  id: string; cityId: number; cityNameAr: string; districtId: number; districtNameAr: string;
  label: string | null; details: string | null; isDefault: boolean;
}
export interface Booking {
  id: string; status: BookingStatus; viewerRole: string; teacherId: string; teacherDisplayName: string;
  studentDisplayName: string; subjectNameAr: string; stageNameAr: string; mode: LessonMode;
  startUtc: string; endUtc: string; startLocal: string; endLocal: string;
  price: number; travelFee: number; total: number; currency: string; expiresAtUtc: string | null;
  statusReason: string | null; startCode: string | null; refundAmount: number | null; createdAtUtc: string; teacherEnded?: boolean;
  seriesId?: string | null; packageDiscountPercent?: number | null; couponDiscount?: number | null; couponCode?: string | null;
  viewerJoined?: boolean;
}
export interface CancellationPreview {
  canCancel: boolean; lessonRefundPercent: number; lessonRefund: number; travelRefund: number; totalRefund: number; currency: string;
}
export interface Payment { id: string; bookingId: string; status: string; amount: number; currency: string; checkoutUrl: string | null }
export interface Notice { id: string; type: string; title: string; body: string; bookingId: string | null; createdAtUtc: string; isRead: boolean }
export interface NoticeList { items: Notice[]; page: number; pageSize: number; totalCount: number; unreadCount: number }
export type NoticeCategory = "Bookings" | "Reminders" | "Payments" | "Reviews" | "Support" | "Account";
export interface NoticePref { category: NoticeCategory; email: boolean; sms: boolean; smsAvailable: boolean }
export interface NoticePrefs { items: NoticePref[]; note: string }
export type TicketCategory = "Booking" | "Payment" | "Teacher" | "Safety" | "Technical" | "Account" | "Other";
export interface Ticket {
  id: string; reference: string; category: TicketCategory; priority: string; status: string; subject: string;
  description: string; bookingId: string | null; createdAtUtc: string; emergencyNumbers?: string[] | null;
}
export interface TicketMessage { id: string; isStaff: boolean; body: string; createdAtUtc: string }
export interface TicketDetail { ticket: Ticket; messages: TicketMessage[] }

export type VerificationStatus = "Draft" | "PendingReview" | "Approved" | "Rejected" | "Suspended";
export interface MyOffer {
  id: string; subjectId: number; subjectNameAr: string; stageId: number; stageNameAr: string;
  mode: LessonMode; price: number; currency: string; durationMinutes: number;
}
export interface MyTeacherProfile {
  userId: string; displayName: string; legalName: string; bio: string; experience: string; qualification: string;
  languages: string[]; lessonModes: LessonMode; status: VerificationStatus; isPublished: boolean; statusReason: string | null;
  offers: MyOffer[]; submitBlockers: string[];
  documents?: MyDocument[]; serviceAreas?: MyServiceArea[];
  pendingChange?: { id: string; payload: { legalName?: string | null; qualification?: string | null; offers?: { subjectId: number; stageId: number; mode: LessonMode; price: number; durationMinutes: number }[] | null }; createdAtUtc: string } | null;
}
export type Day = "Sunday" | "Monday" | "Tuesday" | "Wednesday" | "Thursday" | "Friday" | "Saturday";
export interface AvailabilityRule {
  id: string; dayOfWeek: Day; startLocal: string; endLocal: string; slotMinutes: number; bufferMinutes: number;
  mode: LessonMode; validFrom: string | null; validTo: string | null;
}

export interface PendingTeacher { userId: string; displayName: string; legalName: string; reviewType: "NewProfile" | "ChangeRequest"; status: VerificationStatus; waitingSinceUtc: string | null }
export interface ReviewDocument { id: string; documentType: string; status: string; uploadedAtUtc: string; rejectionReason: string | null }
export interface TeacherForReview extends MyTeacherProfile { documents: ReviewDocument[] }

export interface MyDocument { id: string; documentType: string; status: string; uploadedAtUtc: string; rejectionReason: string | null }
export interface MyServiceArea { cityId: number; districtId: number; districtNameAr: string; travelFee: number; isActive: boolean }

export interface Review { id: string; rating: number; comment: string | null; authorDisplayName: string; createdAtUtc: string; teacherReply: string | null; teacherReplyAtUtc: string | null; authorHasAvatar?: boolean }
export type DisputeReason = "LessonNotHeld" | "TeacherNoShow" | "StudentNoShow" | "QualityIssue" | "SafetyConcern" | "BillingIssue" | "Other";
export interface Dispute {
  id: string; bookingId: string; reason: DisputeReason; details: string; status: "Open" | "Resolved"; openedByRole: string;
  createdAtUtc: string; decision: "Rejected" | "FullRefund" | "PartialRefund" | null; decisionNote: string | null; refundAmount: number | null; decidedAtUtc: string | null;
  appealStatus?: "Pending" | "Upheld" | "Overturned" | null; appealReason?: string | null; appealedAtUtc?: string | null; appealNote?: string | null; canAppeal?: boolean;
}

export interface AdminDisputeListItem { id: string; bookingId: string; reason: DisputeReason; status: "Open" | "Resolved"; decision: Dispute["decision"]; openedByRole: string; createdAtUtc: string; appealStatus?: "Pending" | "Upheld" | "Overturned" | null; appealedAtUtc?: string | null }
export interface AdminDispute {
  dispute: Dispute; bookingStatus: BookingStatus; mode: LessonMode; startUtc: string; endUtc: string; lessonPrice: number; travelFee: number;
  lessonStartedAtUtc: string | null; lessonEndedAtUtc: string | null; completionSource: string | null;
  history: { from: BookingStatus | null; to: BookingStatus; atUtc: string; reason: string | null }[];
  payment: { status: string; amount: number; refundedAmount: number; refundReserved: number; currency: string } | null;
}
export interface AdminTicketListItem {
  id: string; reference: string; category: TicketCategory; priority: string; status: string; subject: string;
  assignedTo: string | null; bookingId: string | null; createdAtUtc: string; updatedAtUtc: string; firstResponseAtUtc: string | null;
}
export interface AdminTicketMessage extends TicketMessage { isInternal: boolean }
export interface AdminTicket {
  ticket: Ticket & { description: string }; createdBy: string; assignedTo: string | null; resolvedAtUtc: string | null;
  messages: AdminTicketMessage[]; booking: { id: string; status: BookingStatus; mode: LessonMode; startUtc: string; lessonPrice: number; travelFee: number; payment: { status: string; amount: number; refundedAmount: number; currency: string } | null } | null;
}

export interface ReviewReportItem { id: string; reviewId: string; rating: number; comment: string | null; reviewStatus: string; reason: string; status: "Open" | "Upheld" | "Dismissed"; createdAtUtc: string }

export interface RescheduleRequest {
  id: string; bookingId: string; status: "Pending" | "Approved" | "Rejected" | "Withdrawn" | "Expired" | "Cancelled";
  requestedByRole: string; requestedByMe: boolean; canRespond: boolean;
  originalStartUtc: string; proposedStartUtc: string; proposedEndUtc: string;
  reason: string | null; responseReason: string | null; expiresAtUtc: string; createdAtUtc: string; respondedAtUtc: string | null;
}

export interface Profile { id: string; fullName: string; displayName: string; gender: string | null; cityId: number | null; locale: string; email: string | null; phoneNumber: string | null; roles: string[]; hasAvatar?: boolean; avatarVersion?: number | null; showAvatarInReviews?: boolean; emailVerified?: boolean; phoneVerified?: boolean; primaryContact?: "Email" | "Phone"; dateOfBirth?: string | null }
export interface ContactStatus { primaryContact: "Email" | "Phone"; secondary: string | null; secondaryVerified: boolean; maskedSecondary: string | null; message: string }
export interface Dependent { id: string; fullName: string; gender: string | null; dateOfBirth: string | null; relationship: "Father" | "Mother" | "Guardian" | "Other" }
export interface Session { familyId: string; deviceInfo: string | null; ipAddress: string | null; lastActiveUtc: string; isCurrent: boolean }
export interface RequiredConsent { documentType: "Terms" | "Privacy" | "GuardianData"; version: string }

export interface BookingMessage { id: string; fromMe: boolean; senderRole: string; body: string; createdAtUtc: string }
export interface EarningItem { bookingId: string; amount: number; kind: string; recognizedAtUtc: string; state: string }
export interface Earnings { currency: string; holding: number; available: number; inPayout: number; paid: number; items: EarningItem[] }

export type BankStatus = "Pending" | "Verified" | "Rejected";
export interface BankAccount { holderName: string; ibanMasked: string; status?: BankStatus; reviewNote?: string | null }
export interface BankReview {
  teacherId: string; teacherName: string; legalName: string; holderName: string; ibanLast4: string; status: BankStatus;
  nameMatches: boolean; teacherApproved: boolean; identityApproved: boolean; reviewNote: string | null; updatedAtUtc: string; verifiedAtUtc: string | null
}
export interface Wallet {
  currency: string; available: number; holding: number; inPayout: number; paid: number;
  minPayoutAmount: number; holdHours: number; bankAccount: BankAccount | null; canWithdraw: boolean; payouts: Payout[];
}

export interface RefundItem {
  id: string; paymentId: string; bookingId: string; amount: number; currency: string; kind: string; status: string; reason: string;
  requestedBy: string | null; approvedBy: string | null; providerReference: string | null; createdAtUtc: string; completedAtUtc: string | null;
}
export interface Payout {
  id: string; teacherId: string; amount: number; currency: string; status: string; providerReference: string | null;
  failureReason: string | null; itemCount: number; requestedAtUtc: string; paidAtUtc: string | null;
}

export interface MessageReportItem { id: string; bookingId: string; messageId: string; reason: string; status: "Open" | "Reviewed" | "Dismissed"; createdAtUtc: string }
export interface ReportedConversation {
  reportId: string; bookingId: string; status: string; reason: string; reportedMessageId: string;
  messages: { id: string; senderRole: string; body: string; createdAtUtc: string; isReported: boolean }[];
}
export interface Dashboard {
  generatedAtUtc: string; todayRiyadh: string;
  bookingsToday: { total: number; awaitingTeacher: number; awaitingPayment: number; confirmed: number; inProgress: number };
  teacherReviewQueue: { pending: number; oldestWaitingSinceUtc: string | null };
  openDisputes: number; pendingAppeals?: number;
  tickets: { open: number; unassigned: number; urgent: number; awaitingFirstResponse: number };
  payments: { failedLast24h: number; needsReview: number; refundsPendingApproval: number; refundsFailed: number };
}
export interface AuditLog { id: string; createdAtUtc: string; actorId: string | null; action: string; entityType: string; entityId: string; correlationId: string | null }

export interface CommissionRule { id: string; rate: number; appliesTo: LessonMode | null; effectiveFromUtc: string; effectiveToUtc: string | null; isActive: boolean }
export interface FinancialReport {
  fromUtc: string; toUtc: string; ledgerBalanced: boolean; paymentsSucceeded: number; paymentsTotal: number;
  refundsSucceeded: number; refundsTotal: number; commissionRecognized: number; teacherAmountRecognized: number;
  payoutsByStatus: Record<string, number>;
}
export interface ReconciliationRun { id: string; runDate: string; provider: string; matchedCount: number; mismatchCount: number; status: string; details: string | null; createdAtUtc: string }

export type DataRequestType = "Access" | "Correction" | "Deletion" | "Objection";
export type DataRequestStatus = "Open" | "InProgress" | "Completed" | "Rejected";
export interface DataRequest {
  id: string; type: DataRequestType; status: DataRequestStatus; details: string; createdAtUtc: string; dueAtUtc: string;
  isOverdue: boolean; resolutionNote: string | null; resolvedAtUtc: string | null;
}
export interface AdminDataRequest extends DataRequest { userId: string; assignedTo: string | null }

export interface LessonNote { bookingId: string; summary: string; homework: string | null; updatedAtUtc: string }

export interface Analytics {
  from: string; to: string; totalBookings: number; completed: number; cancelled: number; cancellationRate: number;
  activeTeachers: number; grossAmount: number; commissionAmount: number; averageBookingValue: number;
  byStatus: { status: string; count: number }[];
  daily: { date: string; bookings: number; completed: number }[];
  topDistricts: { districtId: number; districtNameAr: string; bookings: number; completed: number }[];
}

export interface Package {
  id: string; teacherId: string; subjectId: number; subjectNameAr: string; stageId: number; stageNameAr: string; mode: LessonMode;
  sessions: number; discountPercent: number; durationMinutes: number; listPricePerSession: number; pricePerSession: number;
  listTotal: number; total: number; savings: number; currency: string; isActive: boolean;
}
export interface PackageBooking { seriesId: string; bookings: Booking[]; replayed: boolean }

export interface MyReferral { code: string; rewardAmount: number; rewardValidDays: number; invited: number; rewarded: number }
export interface CouponPreview { code: string; originalPrice: number; discount: number; finalPrice: number; capped: boolean; currency: string }
export interface Coupon {
  id: string; code: string; description: string | null; kind: "Percent" | "Fixed"; value: number; validFromUtc: string; validToUtc: string | null;
  maxRedemptions: number | null; perUserLimit: number; firstBookingOnly: boolean; isActive: boolean; used: number; totalDiscount: number;
}

export interface AdminUser {
  id: string; identifier: string; displayName: string; roles: string[];
  isSuspended: boolean; isVerified: boolean; twoFactorEnabled: boolean; createdAtUtc: string; lockedUntilUtc?: string | null;
}
export interface AdminUserCounts { total: number; active: number; suspended: number; unverified: number; staff: number }
export interface AdminUserList { page: Paged<AdminUser>; counts: AdminUserCounts }

export interface NoShowEvidence {
  ticketId: string; bookingId: string; reporter: "Student" | "Teacher"; mode: string; bookingStatus: BookingStatus;
  startUtc: string; endUtc: string; teacherName: string; studentName: string;
  teacherJoinedAtUtc: string | null; studentJoinedAtUtc: string | null; total: number; currency: string; canDecide: boolean;
}

export interface TeacherQuality {
  windowDays: number; completed: number; cancelledByMe: number; noResponse: number;
  score: number; level: "Excellent" | "Good" | "NeedsWork";
  ratingAverage: number | null; ratingCount: number; tip: string;
}

export interface FunnelStep { key: string; label: string; count: number; rateFromPrevious: number | null }
export interface Funnel { from: string; to: string; steps: FunnelStep[]; overallRate: number }

export type AnnouncementLevel = "Info" | "Success" | "Warning" | "Promo";
export type AnnouncementAudience = "All" | "Guests" | "Students" | "Teachers" | "SignedIn";
export interface PublicAnnouncement {
  id: string; title: string; body: string; level: AnnouncementLevel; audience: AnnouncementAudience;
  linkUrl: string | null; linkLabel: string | null; dismissible: boolean; updatedAtUtc: string;
}
export interface Announcement extends PublicAnnouncement {
  startsAtUtc: string; endsAtUtc: string | null; isActive: boolean; priority: number; isLive: boolean;
}

export interface GuardianLesson {
  bookingId: string; startUtc: string; endUtc: string; subjectName: string; teacherName: string; mode: string; status: string;
  summary: string | null; homework: string | null; noteAtUtc: string | null;
}
export interface GuardianChild {
  id: string; fullName: string; gender: string | null; dateOfBirth: string | null; relationship: Dependent["relationship"];
  completedLessons: number; completedHours: number; upcomingCount: number; pendingHomework: number;
  teachers: string[]; upcoming: GuardianLesson[]; recent: GuardianLesson[];
}
export interface GuardianDashboard { children: GuardianChild[]; totalUpcoming: number; totalCompleted: number }
