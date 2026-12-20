import { lazy, type ComponentType } from 'react';
import { createBrowserRouter, Navigate } from 'react-router';
import { AdminLayout, HostLayout, RequireAuth, RootLayout } from './Layout';
import { HomePage } from '@/features/home/HomePage';
import { ForgotPasswordPage, LoginPage, RegisterPage, ResetPasswordPage, VerifyEmailPage } from '@/features/auth/AuthPages';
import { AuthCallbackPage } from '@/features/auth/ExternalSignIn';
import { NotFoundPage } from '@/features/errors/NotFoundPage';

// Route-level code splitting keeps the first load small.
// eslint-disable-next-line @typescript-eslint/no-explicit-any
type AnyComponent = ComponentType<any>;
function lazyNamed<M, K extends keyof M>(loader: () => Promise<M>, name: K) {
  return lazy(async () => ({ default: (await loader())[name] as Extract<M[K], AnyComponent> }));
}

const SearchPage = lazyNamed(() => import('@/features/search/SearchPage'), 'SearchPage');
const PropertyPage = lazyNamed(() => import('@/features/property/PropertyPage'), 'PropertyPage');
const CheckoutPage = lazyNamed(() => import('@/features/booking/BookingPages'), 'CheckoutPage');
const TripsPage = lazyNamed(() => import('@/features/booking/BookingPages'), 'TripsPage');
const TripDetailPage = lazyNamed(() => import('@/features/booking/BookingPages'), 'TripDetailPage');
const FavoritesPage = lazyNamed(() => import('@/features/favorites/FavoritesPage'), 'FavoritesPage');
const MessagesPage = lazyNamed(() => import('@/features/messages/MessagesPage'), 'MessagesPage');
const NotificationsPage = lazyNamed(() => import('@/features/notifications/NotificationsPage'), 'NotificationsPage');
const ProfilePage = lazyNamed(() => import('@/features/profile/ProfilePage'), 'ProfilePage');
const SupportPage = lazyNamed(() => import('@/features/support/SupportPage'), 'SupportPage');
const BecomeHostPage = lazyNamed(() => import('@/features/host/HostPages'), 'BecomeHostPage');
const HostDashboardPage = lazyNamed(() => import('@/features/host/HostPages'), 'HostDashboardPage');
const HostPerformancePage = lazyNamed(() => import('@/features/host/Performance'), 'HostPerformancePage');
const HostCleaningPage = lazyNamed(() => import('@/features/host/Cleaning'), 'HostCleaningPage');
const CleanerPage = lazyNamed(() => import('@/features/cleaning/CleanerPage'), 'CleanerPage');
const HostPropertiesPage = lazyNamed(() => import('@/features/host/HostPages'), 'HostPropertiesPage');
const HostReservationsPage = lazyNamed(() => import('@/features/host/HostPages'), 'HostReservationsPage');
const HostEarningsPage = lazyNamed(() => import('@/features/host/HostPages'), 'HostEarningsPage');
const HostPromotionsPage = lazyNamed(() => import('@/features/host/Promotions'), 'HostPromotionsPage');
const HostVerificationPage = lazyNamed(() => import('@/features/host/Verification'), 'HostVerificationPage');
const SmartPricingPage = lazyNamed(() => import('@/features/host/SmartPricing'), 'SmartPricingPage');
const TourEditorPage = lazyNamed(() => import('@/features/tour/TourEditor'), 'TourEditorPage');
const PriceAlertsPage = lazyNamed(() => import('@/features/alerts/PriceAlerts'), 'PriceAlertsPage');
const ArrivalGuideEditorPage = lazyNamed(() => import('@/features/arrival/ArrivalGuide'), 'ArrivalGuideEditorPage');
const CalendarSyncPage = lazyNamed(() => import('@/features/host/CalendarSync'), 'CalendarSyncPage');
const SplitSharesPage = lazyNamed(() => import('@/features/split/SplitPayments'), 'SplitSharesPage');
const WishlistsPage = lazyNamed(() => import('@/features/wishlists/WishlistPages'), 'WishlistsPage');
const WishlistPage = lazyNamed(() => import('@/features/wishlists/WishlistPages'), 'WishlistPage');
const JoinWishlistPage = lazyNamed(() => import('@/features/wishlists/WishlistPages'), 'JoinWishlistPage');
const ExperiencesPage = lazyNamed(() => import('@/features/experiences/ExperiencesPages'), 'ExperiencesPage');
const ExperiencePage = lazyNamed(() => import('@/features/experiences/ExperiencesPages'), 'ExperiencePage');
const MyExperienceBookings = lazyNamed(() => import('@/features/experiences/ExperiencesPages'), 'MyExperienceBookings');
const HostExperiencesPage = lazyNamed(() => import('@/features/experiences/HostExperiences'), 'HostExperiencesPage');
const HostReviewsPage = lazyNamed(() => import('@/features/host/HostPages'), 'HostReviewsPage');
const HostCalendarPage = lazyNamed(() => import('@/features/host/HostCalendar'), 'HostCalendarPage');
const NewListingPage = lazyNamed(() => import('@/features/host/ListingWizard'), 'NewListingPage');
const EditListingPage = lazyNamed(() => import('@/features/host/ListingWizard'), 'EditListingPage');
const AdminDashboardPage = lazyNamed(() => import('@/features/admin/AdminPages'), 'AdminDashboardPage');
const AdminUsersPage = lazyNamed(() => import('@/features/admin/AdminPages'), 'AdminUsersPage');
const AdminPropertiesPage = lazyNamed(() => import('@/features/admin/AdminPages'), 'AdminPropertiesPage');
const AdminReservationsPage = lazyNamed(() => import('@/features/admin/AdminPages'), 'AdminReservationsPage');
const AdminPaymentsPage = lazyNamed(() => import('@/features/admin/AdminPages'), 'AdminPaymentsPage');
const AdminReviewsPage = lazyNamed(() => import('@/features/admin/AdminPages'), 'AdminReviewsPage');
const AdminReportsPage = lazyNamed(() => import('@/features/admin/AdminPages'), 'AdminReportsPage');
const AdminAuditPage = lazyNamed(() => import('@/features/admin/AdminPages'), 'AdminAuditPage');
const AdminTrustPage = lazyNamed(() => import('@/features/admin/TrustQueue'), 'AdminTrustPage');

const authed = (el: React.ReactNode) => <RequireAuth>{el}</RequireAuth>;

export const router = createBrowserRouter([
  {
    element: <RootLayout />,
    children: [
      { path: '/', element: <HomePage /> },
      { path: '/search', element: <SearchPage /> },
      { path: '/property/:id', element: <PropertyPage /> },
      { path: '/login', element: <LoginPage /> },
      { path: '/register', element: <RegisterPage /> },
      { path: '/auth/callback', element: <AuthCallbackPage /> },
      { path: '/forgot-password', element: <ForgotPasswordPage /> },
      { path: '/reset-password', element: <ResetPasswordPage /> },
      { path: '/verify-email', element: <VerifyEmailPage /> },
      { path: '/become-a-host', element: <BecomeHostPage /> },
      { path: '/cleaning/:token', element: <CleanerPage /> },
      { path: '/book/:id', element: authed(<CheckoutPage />) },
      { path: '/trips', element: authed(<TripsPage />) },
      { path: '/trips/experiences', element: authed(<MyExperienceBookings />) },
      { path: '/experiences', element: <ExperiencesPage /> },
      { path: '/experiences/:id', element: <ExperiencePage /> },
      { path: '/trips/:id', element: authed(<TripDetailPage />) },
      { path: '/favorites', element: authed(<FavoritesPage />) },
      { path: '/split-payments', element: authed(<SplitSharesPage />) },
      { path: '/price-alerts', element: authed(<PriceAlertsPage />) },
      { path: '/wishlists', element: authed(<WishlistsPage />) },
      { path: '/wishlists/join/:token', element: authed(<JoinWishlistPage />) },
      { path: '/wishlists/:id', element: authed(<WishlistPage />) },
      { path: '/messages', element: authed(<MessagesPage />) },
      { path: '/messages/:conversationId', element: authed(<MessagesPage />) },
      { path: '/notifications', element: authed(<NotificationsPage />) },
      { path: '/profile', element: authed(<ProfilePage />) },
      { path: '/support', element: authed(<SupportPage />) },
      {
        path: '/host',
        element: <HostLayout />,
        children: [
          { index: true, element: <HostDashboardPage /> },
          { path: 'properties', element: <HostPropertiesPage /> },
          { path: 'properties/new', element: <NewListingPage /> },
          { path: 'properties/:id/edit', element: <EditListingPage /> },
          { path: 'properties/:id/pricing', element: <SmartPricingPage /> },
          { path: 'properties/:id/tour', element: <TourEditorPage /> },
          { path: 'properties/:id/arrival', element: <ArrivalGuideEditorPage /> },
          { path: 'properties/:id/calendar-sync', element: <CalendarSyncPage /> },
          { path: 'calendar', element: <HostCalendarPage /> },
          { path: 'cleaning', element: <HostCleaningPage /> },
          { path: 'reservations', element: <HostReservationsPage /> },
          { path: 'earnings', element: <HostEarningsPage /> },
          { path: 'promotions', element: <HostPromotionsPage /> },
          { path: 'verification', element: <HostVerificationPage /> },
          { path: 'experiences', element: <HostExperiencesPage /> },
          { path: 'reviews', element: <HostReviewsPage /> },
          { path: 'performance', element: <HostPerformancePage /> },
          { path: 'analytics', element: <Navigate to="/host/performance" replace /> },
        ],
      },
      {
        path: '/admin',
        element: <AdminLayout />,
        children: [
          { index: true, element: <AdminDashboardPage /> },
          { path: 'users', element: <AdminUsersPage /> },
          { path: 'properties', element: <AdminPropertiesPage /> },
          { path: 'reservations', element: <AdminReservationsPage /> },
          { path: 'payments', element: <AdminPaymentsPage /> },
          { path: 'reviews', element: <AdminReviewsPage /> },
          { path: 'reports', element: <AdminReportsPage /> },
          { path: 'trust', element: <AdminTrustPage /> },
          { path: 'audit', element: <AdminAuditPage /> },
        ],
      },
      { path: '/404', element: <NotFoundPage /> },
      { path: '*', element: <NotFoundPage /> },
    ],
  },
]);
