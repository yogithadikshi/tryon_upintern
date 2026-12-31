import React from 'react';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import DikshiAssistant from './DikshiAssistant';
import { assistantApi } from '../services/api';

jest.mock('../services/api', () => ({
  ...jest.requireActual('../services/api'),
  assistantApi: { chat: jest.fn() },
}));

describe('DikshiAssistant', () => {
  beforeEach(() => {
    assistantApi.chat.mockReset();
  });

  it('sends the exact chat contract and preserves returned context for follow-ups', async () => {
    const firstContext = {
      language: 'English',
      category: 'Necklace',
      previousProductIds: [27],
    };
    assistantApi.chat
      .mockResolvedValueOnce({
        reply: 'Here are some necklaces.',
        language: 'English',
        context: firstContext,
        products: [],
        totalMatches: 0,
      })
      .mockResolvedValueOnce({
        reply: 'I found more options.',
        language: 'English',
        context: firstContext,
        products: [],
        totalMatches: 0,
      });

    render(<DikshiAssistant onTryProduct={jest.fn()} onViewProduct={jest.fn()} />);
    fireEvent.click(screen.getByRole('button', { name: 'Open DIKSHI assistant' }));

    fireEvent.change(screen.getByRole('textbox'), {
      target: { value: 'Show me necklaces' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Send' }));
    expect(await screen.findByText('Here are some necklaces.')).toBeInTheDocument();
    expect(assistantApi.chat).toHaveBeenNthCalledWith(1, {
      message: 'Show me necklaces',
    });

    fireEvent.change(screen.getByRole('textbox'), {
      target: { value: 'More affordable options' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Send' }));
    expect(await screen.findByText('I found more options.')).toBeInTheDocument();
    expect(assistantApi.chat).toHaveBeenNthCalledWith(2, {
      message: 'More affordable options',
      context: firstContext,
    });
  });

  it('displays catalogue product data and connects both product actions', async () => {
    const product = {
      productId: 27,
      productName: 'Ruby Gold Necklace',
      itemCode: 'RN-27',
      price: 12500,
      metalType: 'Gold',
      gender: 'Female',
      category: 'Necklace',
      primaryImage: '/images/ruby-necklace.jpg',
      images: [
        {
          imageId: 9,
          imagePath: '/images/ruby-necklace.jpg',
          isPrimary: true,
          displayOrder: 1,
        },
      ],
    };
    assistantApi.chat.mockResolvedValue({
      reply: 'This necklace matches your request.',
      language: 'English',
      context: { language: 'English' },
      products: [product],
      totalMatches: 21,
    });
    const onTryProduct = jest.fn();
    const onViewProduct = jest.fn();

    render(
      <DikshiAssistant
        onTryProduct={onTryProduct}
        onViewProduct={onViewProduct}
      />
    );
    fireEvent.click(screen.getByRole('button', { name: 'Open DIKSHI assistant' }));
    fireEvent.change(screen.getByRole('textbox'), {
      target: { value: 'Find a necklace' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Send' }));

    expect(await screen.findByAltText('Ruby Gold Necklace')).toHaveAttribute(
      'src',
      'http://localhost:5143/images/ruby-necklace.jpg'
    );
    expect(screen.getByText('₹12,500')).toBeInTheDocument();
    expect(screen.getByText('Necklace · Gold · Female')).toBeInTheDocument();
    expect(screen.getByText('Showing 1 of 21 matching products.')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Try This Product' }));
    expect(onTryProduct).toHaveBeenCalledWith(product);

    fireEvent.click(screen.getByRole('button', { name: 'Open DIKSHI assistant' }));
    fireEvent.change(screen.getByRole('textbox'), {
      target: { value: 'Show it in the collection' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Send' }));
    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'View in Collection' })).toBeInTheDocument();
    });
    fireEvent.click(screen.getByRole('button', { name: 'View in Collection' }));
    expect(onViewProduct).toHaveBeenCalledWith(product);
  });

  it('labels NULL-price catalogue products as Price on Request', async () => {
    assistantApi.chat.mockResolvedValue({
      reply: 'Here is an unpriced catalogue item.',
      language: 'English',
      context: { language: 'English' },
      products: [
        {
          productId: 87,
          productName: 'Oxidised silver earring',
          price: null,
          metalType: 'Silver',
          gender: 'Female',
          category: 'Earrings',
        },
      ],
      totalMatches: 1,
    });

    render(
      <DikshiAssistant
        onTryProduct={jest.fn()}
        onViewProduct={jest.fn()}
      />
    );
    fireEvent.click(screen.getByRole('button', { name: 'Open DIKSHI assistant' }));
    fireEvent.change(screen.getByRole('textbox'), {
      target: { value: 'Show silver earrings' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Send' }));

    expect(await screen.findByText('Price on Request')).toBeInTheDocument();
    expect(screen.getByText('Showing 1 of 1 matching products.')).toBeInTheDocument();
  });

  it('renders result counts and product actions in Tanglish for romanized Tamil input', async () => {
    assistantApi.chat.mockResolvedValue({
      reply: 'Ungalukku pidicha maadhiri simple designs idho.',
      language: 'Tamil',
      context: { language: 'Tamil' },
      products: [
        {
          productId: 12,
          productName: 'Simple Necklace',
          price: null,
          metalType: 'Gold',
          gender: 'Female',
          category: 'Necklace',
        },
      ],
      totalMatches: 4,
    });

    render(
      <DikshiAssistant
        onTryProduct={jest.fn()}
        onViewProduct={jest.fn()}
      />
    );
    fireEvent.click(screen.getByRole('button', { name: 'Open DIKSHI assistant' }));
    fireEvent.change(screen.getByRole('textbox'), {
      target: { value: 'Enakku simple ah irukura necklace venum' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Send' }));

    expect(await screen.findByText('4 products-la 1 kaamikappadudhu.')).toBeInTheDocument();
    expect(screen.getByText('Vilai ketu therinjikonga')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Indha jewellery try pannunga' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Collection-la paarunga' })).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Message type pannunga...' })).toBeInTheDocument();
  });
});
