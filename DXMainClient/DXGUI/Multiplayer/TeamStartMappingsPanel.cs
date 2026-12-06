﻿using System;
using System.Collections.Generic;
using System.Linq;
using DTAClient.Domain.Multiplayer;
using Microsoft.Xna.Framework;
using Rampastring.XNAUI;
using Rampastring.XNAUI.XNAControls;

namespace DTAClient.DXGUI.Multiplayer
{
    public class TeamStartMappingsPanel : XNAPanel
    {
        private const int GRID_COLUMN_WIDTH = 50;
        private const int GRID_ROW_HEIGHT = 26;
        private const int GRID_MARGIN_X = 3;
        private const int VISIBLE_GRID_ROWS = 2;

        public event EventHandler MappingChanged;

        private readonly List<TeamStartMappingPanel> mappingPanels = new List<TeamStartMappingPanel>();

        /// <summary>
        /// Holds the mapping panels in a scrolling grid when there are more of them than fit.
        /// Null when the panels are laid out by the owner, as they are for eight starts.
        /// </summary>
        private LobbyScrollPanel scrollPanel;

        public TeamStartMappingsPanel(WindowManager windowManager) : base(windowManager)
        {
            DrawBorders = false;
        }

        public List<TeamStartMappingPanel> GetTeamStartMappingPanels() => mappingPanels.ToList();

        public void EnableControls(bool enable) =>
            GetTeamStartMappingPanels().ForEach(panel => panel.EnableControls(enable));

        public List<TeamStartMapping> GetTeamStartMappings()
        {
            return GetTeamStartMappingPanels()
                .Select(panel => panel.GetTeamStartMapping())
                .Where(mapping => mapping.IsValid)
                .ToList();
        }

        /// <summary>
        /// Puts the mapping panels added after this call in a vertically scrolling grid that shows
        /// two rows at once, for maps with more starting locations than the eight that fit.
        /// </summary>
        public void UseScrollingGrid()
        {
            if (scrollPanel != null)
                return;

            scrollPanel = new LobbyScrollPanel(WindowManager);
            scrollPanel.Name = "teamStartMappingsScrollPanel";
            scrollPanel.ScrollStep = GRID_ROW_HEIGHT;
            AddChild(scrollPanel);

            ClientRectangleUpdated += (sender, e) => LayoutGrid();
        }

        public void AddMappingPanel(TeamStartMappingPanel teamStartMappingPanel)
        {
            teamStartMappingPanel.OptionsChanged += (sender, args) => MappingChanged?.Invoke(sender, args);
            mappingPanels.Add(teamStartMappingPanel);

            if (scrollPanel != null)
                scrollPanel.Content.AddChild(teamStartMappingPanel);
            else
                AddChild(teamStartMappingPanel);
        }

        /// <summary>
        /// Shows the mapping panels of the first given number of starting locations and hides and
        /// clears the rest, so that a map's mappings only cover its own starting locations.
        /// </summary>
        public void SetShownMappingCount(int count)
        {
            for (int i = 0; i < mappingPanels.Count; i++)
            {
                bool shown = i < count;

                if (!shown)
                    mappingPanels[i].ClearSelections();

                mappingPanels[i].Visible = shown;
                mappingPanels[i].Enabled = shown;
            }

            LayoutGrid();
        }

        private void LayoutGrid()
        {
            if (scrollPanel == null)
                return;

            // Stay inside the parent panel, which the default layout extends past.
            int width = Parent == null ? Width : Math.Min(Width, Parent.Width - X);
            scrollPanel.ClientRectangle = new Rectangle(0, 0, width, GRID_ROW_HEIGHT * VISIBLE_GRID_ROWS);

            int scrollBarWidth = AssetLoader.AssetExists("sbUpArrow.png") ? AssetLoader.LoadTexture("sbUpArrow.png").Width : 0;
            int columnCount = Math.Max(1, (width - scrollBarWidth - GRID_MARGIN_X) / GRID_COLUMN_WIDTH);

            for (int i = 0; i < mappingPanels.Count; i++)
            {
                mappingPanels[i].ClientRectangle = new Rectangle(GRID_MARGIN_X + ((i % columnCount) * GRID_COLUMN_WIDTH),
                    (i / columnCount) * GRID_ROW_HEIGHT, GRID_COLUMN_WIDTH - 4, GRID_ROW_HEIGHT - 4);
            }

            scrollPanel.RefreshContentSize();
        }

        public void SetTeamStartMappings(List<TeamStartMapping> teamStartMappings)
        {
            var teamStartMappingPanels = GetTeamStartMappingPanels();
            for (int i = 0; i < teamStartMappingPanels.Count; i++)
            {
                if (teamStartMappings.Count <= i)
                {
                    teamStartMappingPanels[i].ClearSelections();
                    continue;
                }

                var teamStartMapping = teamStartMappings[i];
                teamStartMappingPanels[i].SetTeamStartMapping(teamStartMapping);
            }
        }
    }
}
