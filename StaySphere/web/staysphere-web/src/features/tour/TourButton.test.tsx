import { render, screen } from '@testing-library/react';
import { TourButton } from './TourButton';

const scene = (id: string, name: string, sortOrder: number) =>
  ({ id, name, url: `/t/${id}.jpg`, thumbnailUrl: `/t/${id}_t.jpg`, sortOrder, initialYaw: 0, hotspots: [] });

describe('TourButton', () => {
  it('offers the tour with its room count', () => {
    render(<TourButton scenes={[scene('a', 'Hall', 0), scene('b', 'Lounge', 1), scene('c', 'Bedroom', 2)]} title="Alfama townhouse" />);
    expect(screen.getByRole('button', { name: /Take the 360° tour/ })).toHaveTextContent('(3 rooms)');
  });

  it('shows nothing for a listing without a tour', () => {
    const { container } = render(<TourButton scenes={[]} title="Plain flat" />);
    expect(container).toBeEmptyDOMElement();
  });
});
