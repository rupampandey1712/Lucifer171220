// Types generated from the API's OpenAPI document (npm run gen:api). Never hand-edit schema.d.ts.
import type { components } from './schema';

type S = components['schemas'];

export type UserDto = S['Auth.UserDto'];
export type AuthResponse = S['Auth.AuthResponse'];
export type PropertyCard = S['Properties.PropertyCardDto'];
export type PropertyDetail = S['Properties.PropertyDetailDto'];
export type AmenityDto = S['Properties.AmenityDto'];
export type ImageDto = S['Properties.ImageDto'];
export type UpdatePropertyRequest = S['Properties.UpdatePropertyRequest'];
export type HostPropertyListItem = S['Properties.HostPropertyListItemDto'];
export type DestinationDto = S['Search.DestinationDto'];
export type GeocodeResult = S['Search.GeocodeResultDto'];
export type SearchSort = S['Search.SearchSort'];
export type QuoteDto = S['Booking.QuoteDto'];
export type AvailabilityDto = S['Booking.AvailabilityDto'];
export type ReservationDto = S['Booking.ReservationDto'];
export type CancellationPreview = S['Booking.CancellationPreviewDto'];
export type SeasonalPriceDto = S['Booking.SeasonalPriceDto'];
export type PaymentDto = S['Payments.PaymentDto'];
export type EarningsSummary = S['Payments.EarningsSummaryDto'];
export type PayoutSummary = S['Payments.PayoutSummaryDto'];
export type PayoutAccount = S['Payments.PayoutAccountDto'];
export type PayoutOnboarding = S['Payments.PayoutOnboardingDto'];
export type PayoutDto = S['Payments.PayoutDto'];
export type PromotionDto = S['Booking.PromotionDto'];
export type ConsentDto = S['Auth.ConsentDto'];
export type HostVerificationDto = S['Auth.HostVerificationDto'];
export type IdentityCheckDto = S['Auth.IdentityCheckDto'];
export type SearchInsightsDto = S['Search.SearchInsightsDto'];
export type CountryDto = S['Search.CountryDto'];
export type ReviewDto = S['Reviews.ReviewDto'];
export type RatingSummary = S['Reviews.RatingSummaryDto'];
export type ConversationDto = S['Engagement.ConversationDto'];
export type MessageDto = S['Engagement.MessageDto'];
export type MessageTranslation = S['Engagement.MessageTranslationDto'];
export type TranslationOptions = S['Engagement.TranslationOptionsDto'];
export type NotificationDto = S['Engagement.NotificationDto'];
export type TicketDto = S['Support.TicketDto'];
export type AdminDashboard = S['Admin.AdminDashboardDto'];
export type HostDashboard = S['Admin.HostDashboardDto'];
export type HostPerformance = S['Hosting.HostPerformanceDto'];
export type PerformanceKpis = S['Hosting.PerformanceKpisDto'];
export type ListingPerformance = S['Hosting.ListingPerformanceDto'];
export type AdminUser = S['Admin.AdminUserDto'];
export type AdminProperty = S['Admin.AdminPropertyDto'];
export type AuditLog = S['Admin.AuditLogDto'];
export type FraudAlert = S['Admin.FraudAlertDto'];
export type FraudQueueSummary = S['Admin.FraudQueueSummaryDto'];
export type ResolveFraudAlertRequest = S['Admin.ResolveFraudAlertRequest'];
export type ReportDto = S['Admin.ReportDto'];
export type AssistantReply = S['Ai.AssistantReplyDto'];
export type ConfirmActionResult = S['Ai.ConfirmActionResultDto'];
export type AgentInfo = S['Ai.AgentInfoDto'];
export type ExchangeRates = S['ExchangeRates'];

export interface Paged<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages?: number;
  nextCursor?: string | null;
}

export interface WeatherDay { date: string; minC: number; maxC: number; weatherCode: number; summary: string }
export interface WeatherResult { currentTempC?: number | null; currentSummary?: string | null; daily: WeatherDay[]; source: string }
export type InterpretedSearch = S['Search.InterpretedSearchDto'];
export type ReviewInsights = S['Reviews.ReviewInsightsDto'];
export type PricingSuggestion = S['Booking.PricingSuggestionDto'];
export type TripPlan = S['Booking.TripPlanDto'];
export type Wishlist = S['Engagement.WishlistDto'];
export type TourScene = S['Properties.TourSceneDto'];
export type TourHotspot = S['Properties.TourHotspotDto'];
export type WishlistItem = S['Engagement.WishlistItemDto'];
export type WishlistSummary = S['Engagement.WishlistSummaryDto'];
export type WishlistInvitePreview = S['Engagement.WishlistInvitePreviewDto'];
export type TripPlanItem = S['Booking.TripPlanItemDto'];
export type ExperienceCard = S['Experiences.ExperienceCardDto'];
export type ExperienceDetail = S['Experiences.ExperienceDetailDto'];
export type ExperienceSlot = S['Experiences.ExperienceSlotDto'];
export type ExperienceBooking = S['Experiences.ExperienceBookingDto'];
export type SplitPayment = S['Payments.SplitPaymentDto'];
export type SplitShare = S['Payments.SplitShareDto'];
export type MySplitShare = S['Payments.MySplitShareDto'];
export type PriceAlert = S['Engagement.PriceAlertDto'];
export type ArrivalGuide = S['Properties.ArrivalGuideDto'];
export type HostArrivalGuide = S['Properties.HostArrivalGuideDto'];
export type ArrivalGuideRequest = S['Properties.ArrivalGuideRequest'];
export type ListingDraft = S['Properties.ListingDraftDto'];
export type CalendarSync = S['Properties.CalendarSyncDto'];
export type CalendarImport = S['Properties.CalendarImportDto'];
