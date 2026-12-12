import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { Link, MemoryRouter, Route, Routes } from 'react-router';
import { DataTable, Modal, PageHeader } from '@/components/ui';
import { SearchBar } from '@/components/SearchBar';
import { renderWithProviders } from '@/test/utils';
import { RouteAnnouncer, usePageTitle } from './a11y';

function json(body: unknown) {
  return new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });
}

describe('page titles', () => {
  it('PageHeader names the browser tab after the page', () => {
    renderWithProviders(<PageHeader title="Trips" />);
    expect(document.title).toBe('Trips · StaySphere');
  });

  it('usePageTitle leaves the title alone until there is one', () => {
    document.title = 'Before';
    function Page({ title }: { title?: string }) { usePageTitle(title); return null; }
    const { rerender } = render(<Page />);
    expect(document.title).toBe('Before');
    rerender(<Page title="Lisbon loft" />);
    expect(document.title).toBe('Lisbon loft · StaySphere');
  });
});

describe('RouteAnnouncer', () => {
  function App() {
    return (
      <MemoryRouter initialEntries={['/']}>
        <RouteAnnouncer />
        <nav><Link to="/trips">Trips</Link><Link to="/untitled">Untitled</Link></nav>
        <main id="main">
          <Routes>
            <Route path="/" element={<h1>Home</h1>} />
            <Route path="/trips" element={<PageHeader title="Trips" />} />
            <Route path="/untitled" element={<h1>Saved places</h1>} />
          </Routes>
        </main>
      </MemoryRouter>
    );
  }

  it('says nothing on first load, then announces the new page and moves focus to its heading', async () => {
    render(<App />);
    expect(screen.getByTestId('route-announcer')).toBeEmptyDOMElement();
    await userEvent.click(screen.getByRole('link', { name: 'Trips' }));
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Trips' })).toHaveFocus());
    expect(screen.getByTestId('route-announcer')).toHaveTextContent('Trips · StaySphere');
  });

  it("titles a page that doesn't set its own title from its heading", async () => {
    render(<App />);
    await userEvent.click(screen.getByRole('link', { name: 'Trips' }));
    await waitFor(() => expect(screen.getByTestId('route-announcer')).toHaveTextContent('Trips'));
    await userEvent.click(screen.getByRole('link', { name: 'Untitled' }));
    await waitFor(() => expect(screen.getByTestId('route-announcer')).toHaveTextContent('Saved places · StaySphere'));
    expect(document.title).toBe('Saved places · StaySphere');
    expect(screen.getByRole('heading', { name: 'Saved places' })).toHaveFocus();
  });
});

describe('Modal', () => {
  function Opener({ onClose }: { onClose?: () => void }) {
    const [open, setOpen] = useState(false);
    return (
      <>
        <button onClick={() => setOpen(true)}>Open dialog</button>
        <Modal open={open} onClose={() => { onClose?.(); setOpen(false); }} title="Edit stay">
          <input aria-label="Name" />
          <button>Save</button>
        </Modal>
      </>
    );
  }

  it('is named by its title, keeps Tab inside, and Escape returns focus to the opener', async () => {
    const onClose = vi.fn();
    render(<Opener onClose={onClose} />);
    const opener = screen.getByRole('button', { name: 'Open dialog' });
    await userEvent.click(opener);
    const dialog = screen.getByRole('dialog', { name: 'Edit stay' });
    expect(dialog).toHaveFocus();

    await userEvent.tab();
    expect(screen.getByRole('button', { name: 'Close' })).toHaveFocus();
    await userEvent.tab();
    expect(screen.getByLabelText('Name')).toHaveFocus();
    await userEvent.tab();
    expect(screen.getByRole('button', { name: 'Save' })).toHaveFocus();
    await userEvent.tab(); // wraps around instead of leaving the dialog
    expect(screen.getByRole('button', { name: 'Close' })).toHaveFocus();
    await userEvent.tab({ shift: true });
    expect(screen.getByRole('button', { name: 'Save' })).toHaveFocus();

    await userEvent.keyboard('{Escape}');
    expect(onClose).toHaveBeenCalledTimes(1);
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(opener).toHaveFocus();
  });
});

describe('DataTable', () => {
  it('gives an empty action column header a name for screen readers', () => {
    render(<DataTable rows={[{ id: '1', name: 'Loft' }]} rowKey={(r) => r.id}
      columns={[{ header: 'Listing', cell: (r) => r.name }, { header: '', cell: () => <button>Edit</button> }]} />);
    expect(screen.getByRole('columnheader', { name: 'Actions' })).toBeInTheDocument();
  });
});

describe('SearchBar destination combobox', () => {
  it('moves through suggestions with the arrow keys and picks one with Enter', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async () => json(['Lisbon, Portugal', 'Lima, Peru']));
    renderWithProviders(<SearchBar />);
    const input = screen.getByRole('combobox', { name: 'Where' });
    expect(input).toHaveAttribute('aria-expanded', 'false');

    await userEvent.type(input, 'Li');
    const list = await screen.findByRole('listbox', { name: 'Suggested destinations' });
    expect(input).toHaveAttribute('aria-expanded', 'true');
    expect(input).toHaveAttribute('aria-controls', list.id);

    await userEvent.keyboard('{ArrowDown}{ArrowDown}');
    const lima = screen.getByRole('option', { name: 'Lima, Peru' });
    expect(lima).toHaveAttribute('aria-selected', 'true');
    expect(input).toHaveAttribute('aria-activedescendant', lima.id);

    await userEvent.keyboard('{Enter}');
    expect(input).toHaveValue('Lima');
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
  });

  it('closes the list with Escape and keeps what was typed', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async () => json(['Lisbon, Portugal']));
    renderWithProviders(<SearchBar />);
    const input = screen.getByRole('combobox', { name: 'Where' });
    await userEvent.type(input, 'Lis');
    await screen.findByRole('listbox');
    await userEvent.keyboard('{Escape}');
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
    expect(input).toHaveValue('Lis');
    expect(input).toHaveFocus();
  });
});
